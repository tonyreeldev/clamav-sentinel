namespace ClamAVSentinel.Core.Protection;

/// <summary>Datos de <see cref="ProtectionMonitor.StatusChanged"/>.</summary>
public sealed class ProtectionStatusChangedEventArgs(ProtectionStatus? previous, ProtectionStatus current) : EventArgs
{
    /// <summary>Estado anterior; null en el primer sondeo.</summary>
    public ProtectionStatus? Previous { get; } = previous;

    public ProtectionStatus Current { get; } = current;
}

/// <summary>Datos de <see cref="ProtectionMonitor.ProtectionLost"/> y <see cref="ProtectionMonitor.ProtectionRestored"/>.</summary>
public sealed class ProtectionTransitionEventArgs(ProtectionStatus current, IReadOnlyList<string> productNames) : EventArgs
{
    public ProtectionStatus Current { get; } = current;

    /// <summary>
    /// Caída: antivirus que protegían en el sondeo anterior. Recuperación: los que protegen ahora.
    /// </summary>
    public IReadOnlyList<string> ProductNames { get; } = productNames;
}

/// <summary>
/// Sondea la protección del equipo cada cierto tiempo (60 s por defecto) y avisa de los cambios (spec 5.0).
/// <para>
/// <see cref="ProtectionLost"/> se dispara una sola vez cuando el equipo pasa de protegido (algún antivirus con tiempo
/// real) a desprotegido, y no se repite mientras siga así; si se recupera (<see cref="ProtectionRestored"/>) y vuelve
/// a caer, se dispara otra vez. Un sondeo sin datos (<see cref="ProtectionStatus.IsConclusive"/> = false) no cuenta
/// como caída ni como recuperación. Si el primer sondeo ya da "sin protección" no hay alerta: no se perdió nada.
/// </para>
/// <para>Los eventos llegan desde un hilo del pool: la interfaz debe pasarlos a su hilo.</para>
/// </summary>
public sealed class ProtectionMonitor : IDisposable
{
    public static readonly TimeSpan DefaultInterval = TimeSpan.FromSeconds(60);

    private readonly IProtectionProbe _probe;
    private readonly TimeProvider _timeProvider;
    private readonly SemaphoreSlim _pollLock = new(1, 1);
    private readonly CancellationTokenSource _disposeCts = new();
    private readonly Lock _timerLock = new();
    private ITimer? _timer;
    private bool? _wasProtected;
    private IReadOnlyList<string> _lastProtecting = [];
    private bool _disposed;

    /// <param name="probe">Sonda del SO.</param>
    /// <param name="interval">Cada cuánto sondear; por defecto <see cref="DefaultInterval"/>.</param>
    /// <param name="timeProvider">Reloj (en pruebas, uno falso); por defecto el del sistema.</param>
    public ProtectionMonitor(IProtectionProbe probe, TimeSpan? interval = null, TimeProvider? timeProvider = null)
    {
        ArgumentNullException.ThrowIfNull(probe);
        Interval = interval ?? DefaultInterval;
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(Interval, TimeSpan.Zero, nameof(interval));
        _probe = probe;
        _timeProvider = timeProvider ?? TimeProvider.System;
    }

    public TimeSpan Interval { get; }

    /// <summary>Último estado obtenido; null antes del primer sondeo.</summary>
    public ProtectionStatus? Current { get; private set; }

    /// <summary>Cambió algo del estado (incluye el primer sondeo).</summary>
    public event EventHandler<ProtectionStatusChangedEventArgs>? StatusChanged;

    /// <summary>El antivirus o su tiempo real se apagó. Una vez por caída.</summary>
    public event EventHandler<ProtectionTransitionEventArgs>? ProtectionLost;

    /// <summary>Tras una caída, algún antivirus vuelve a proteger con tiempo real.</summary>
    public event EventHandler<ProtectionTransitionEventArgs>? ProtectionRestored;

    /// <summary>Empieza a sondear: uno inmediato y luego cada <see cref="Interval"/>. Llamarlo dos veces no hace nada.</summary>
    public void Start()
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        lock (_timerLock)
        {
            _timer ??= _timeProvider.CreateTimer(_ => _ = PollFromTimerAsync(), null, TimeSpan.Zero, Interval);
        }
    }

    /// <summary>Deja de sondear (se puede volver a <see cref="Start"/>).</summary>
    public void Stop()
    {
        lock (_timerLock)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>
    /// Sondea ya, sin esperar al temporizador (p. ej. al volver de suspensión). Si hay un sondeo en curso, espera a
    /// que termine y hace otro. Nunca lanza por fallos de la sonda: los deja en el estado como desconocido.
    /// </summary>
    public async Task<ProtectionStatus> PollNowAsync(CancellationToken cancellationToken = default)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, _disposeCts.Token);
        await _pollLock.WaitAsync(linked.Token).ConfigureAwait(false);
        try
        {
            return await PollCoreAsync(linked.Token).ConfigureAwait(false);
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task PollFromTimerAsync()
    {
        // Si el anterior sigue en curso (WMI lento), este tic se salta.
        if (_disposed || !_pollLock.Wait(0))
            return;
        try
        {
            await PollCoreAsync(_disposeCts.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            // Se cerró el monitor.
        }
        finally
        {
            _pollLock.Release();
        }
    }

    private async Task<ProtectionStatus> PollCoreAsync(CancellationToken cancellationToken)
    {
        ProtectionStatus status;
        try
        {
            status = await _probe.ProbeAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            status = ProtectionStatus.Unknown(_probe.GetType().Name, ex.Message);
        }

        var previous = Current;
        Current = status;
        if (!status.Equals(previous))
            StatusChanged?.Invoke(this, new ProtectionStatusChangedEventArgs(previous, status));

        if (!status.IsConclusive)
            return status;

        var isProtected = status.IsProtected;
        var protecting = status.Products.Where(p => p.IsProtecting).Select(p => p.Name).ToList();
        var wasProtected = _wasProtected;
        _wasProtected = isProtected;

        if (wasProtected == true && !isProtected)
            ProtectionLost?.Invoke(this, new ProtectionTransitionEventArgs(status, _lastProtecting));
        else if (wasProtected == false && isProtected)
            ProtectionRestored?.Invoke(this, new ProtectionTransitionEventArgs(status, protecting));

        if (isProtected)
            _lastProtecting = protecting;
        return status;
    }

    public void Dispose()
    {
        if (_disposed)
            return;
        _disposed = true;
        Stop();
        // Sin Dispose del CTS: un sondeo en curso aún puede leer su token; sin temporizador propio no retiene nada.
        _disposeCts.Cancel();
    }
}
