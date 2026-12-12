using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.Core.Scanning;

/// <summary>Resultado de pedir un análisis: la sesión iniciada o el motivo del rechazo.</summary>
public sealed record ScanStartResult(ScanSession? Session, string? Error)
{
    public bool Started => Session is not null;
}

/// <summary>
/// Un solo análisis activo a la vez, para la app y el escaneo programado. Reenvía solo los eventos de la sesión
/// actual: lo que llegue tarde de una sesión detenida no se mezcla con la siguiente.
/// </summary>
public sealed class ScanCoordinator
{
    private readonly object _lock = new();
    private readonly Func<ScanRequest, ScanSession> _sessionFactory;
    private ScanSession? _current;

    /// <param name="environmentProvider">Entorno al iniciar cada sesión (ajustes del momento).</param>
    public ScanCoordinator(Func<ScanEnvironment> environmentProvider)
        : this(request => new ScanSession(request, environmentProvider()))
    {
    }

    /// <summary>Con fábrica de sesiones propia (pruebas).</summary>
    public ScanCoordinator(Func<ScanRequest, ScanSession> sessionFactory)
    {
        _sessionFactory = sessionFactory;
    }

    public ScanSession? Current
    {
        get
        {
            lock (_lock)
            {
                return _current;
            }
        }
    }

    /// <summary>true si hay un análisis pendiente, en curso o en pausa (uno que se está deteniendo no cuenta).</summary>
    public bool IsBusy => Current?.IsActive == true;

    public event EventHandler<ScanSession>? SessionStarted;

    public event EventHandler<ScanProgress>? ProgressChanged;

    public event EventHandler<ScanStateChangedEventArgs>? StateChanged;

    public event EventHandler<ScanDetectionEventArgs>? ThreatDetected;

    public event EventHandler<ScanResult>? Finished;

    /// <summary>Inicia un análisis o, si ya hay uno activo, lo rechaza al instante con el motivo.</summary>
    public ScanStartResult TryStart(ScanRequest request)
    {
        ScanSession session;
        lock (_lock)
        {
            // Se mira el estado vivo de la sesión, no una marca guardada que pudiera quedar vieja.
            if (_current is { IsActive: true })
            {
                return new ScanStartResult(null, Strings.Get("ScanAlreadyRunning"));
            }
            session = _sessionFactory(request);
            Subscribe(session);
            _current = session;
        }
        SessionStarted?.Invoke(this, session);
        session.StartAsync();
        return new ScanStartResult(session, null);
    }

    private void Subscribe(ScanSession session)
    {
        session.ProgressChanged += (s, e) => Forward(s, () => ProgressChanged?.Invoke(this, e));
        session.StateChanged += (s, e) => Forward(s, () => StateChanged?.Invoke(this, e));
        session.ThreatDetected += (s, e) => Forward(s, () => ThreatDetected?.Invoke(this, e));
        // El resultado final siempre se reenvía (la UI y el historial lo esperan aunque ya haya otra sesión).
        session.Finished += (_, e) => Finished?.Invoke(this, e);
    }

    private void Forward(object? sender, Action raise)
    {
        if (ReferenceEquals(sender, Current))
        {
            raise();
        }
    }
}
