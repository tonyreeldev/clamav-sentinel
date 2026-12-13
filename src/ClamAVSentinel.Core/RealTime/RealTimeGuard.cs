using System.Globalization;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Exclusions;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Logging;
using ClamAVSentinel.Core.Scanning;

namespace ClamAVSentinel.Core.RealTime;

/// <summary>
/// Protección en tiempo real (spec 5.1): un <see cref="FileSystemWatcher"/> recursivo por carpeta, cola con calma
/// por ruta, reintentos si el archivo está bloqueado y análisis con el escáner que entrega el proveedor (clamd de la
/// app). El estado expuesto es el real: <see cref="StartAsync"/> siempre reintenta, aunque ya esté en Error.
/// </summary>
/// <remarks>
/// Un solo archivo a la vez: el tiempo real no compite con los análisis manuales por las conexiones de clamd.
/// Cada activación es una "sesión" propia; los avisos tardíos de una sesión anterior se descartan.
/// </remarks>
public sealed class RealTimeGuard : IAsyncDisposable
{
    /// <summary>Categoría del <see cref="OperationLog"/>.</summary>
    public const string LogCategory = "realtime";

    /// <summary>Tamaño del buffer de cada vigilante (el máximo que admite Windows es 64 KiB).</summary>
    public const int WatcherBufferSize = 64 * 1024;

    private const long Mb = 1024 * 1024;

    private readonly RealTimeEnvironment _env;
    private readonly TimeProvider _time;
    private readonly RealTimeTimings _timings;
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly object _stateLock = new();
    private readonly StringComparer _pathComparer =
        OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;

    private Session? _session;
    private RealTimeState _state = RealTimeState.Off;
    private string? _reason;
    private DateTimeOffset? _pausedUntil;
    private IReadOnlyList<string> _watched = [];
    private IReadOnlyList<string> _missing = [];
    private bool _disposed;
    // Archivos recién restaurados desde la cuarentena: no se vuelven a analizar durante RestoreGrace (si no, el tiempo
    // real los mandaría de vuelta a la cuarentena a los 2 s). Vive en el guardián, no en la sesión: sobrevive reinicios.
    private readonly Dictionary<string, DateTimeOffset> _restored;

    /// <summary>Cuánto se respeta una restauración antes de volver a vigilar ese archivo.</summary>
    public static readonly TimeSpan RestoreGrace = TimeSpan.FromMinutes(2);

    public RealTimeGuard(RealTimeEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(environment);
        _env = environment;
        _time = environment.Time;
        _timings = environment.Timings;
        _restored = new Dictionary<string, DateTimeOffset>(_pathComparer);
    }

    /// <summary>El usuario restauró estos archivos: no se analizan (ni vuelven a la cuarentena) por un rato.</summary>
    public void IgnoreRestored(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var until = _time.GetUtcNow() + RestoreGrace;
        lock (_stateLock)
        {
            foreach (var p in paths)
            {
                _restored[Path.GetFullPath(p)] = until;
            }
        }
    }

    private bool IsRecentlyRestored(string path)
    {
        var now = _time.GetUtcNow();
        lock (_stateLock)
        {
            if (!_restored.TryGetValue(path, out var until))
            {
                return false;
            }
            if (until > now)
            {
                return true;
            }
            _restored.Remove(path);
            return false;
        }
    }

    /// <summary>La pausa llegó a su hora: se quita y se avisa (la tarjeta y la bandeja dejan de decir "en pausa").</summary>
    private bool ClearExpiredPause(DateTimeOffset now)
    {
        lock (_stateLock)
        {
            if (_pausedUntil is { } until && until <= now)
            {
                _pausedUntil = null;
                return true;
            }
            return false;
        }
    }

    public RealTimeState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    /// <summary>Motivo del estado Error (texto para el usuario), o null.</summary>
    public string? Reason
    {
        get
        {
            lock (_stateLock)
            {
                return _reason;
            }
        }
    }

    /// <summary>Hasta cuándo está en pausa (UTC), o null si no lo está.</summary>
    public DateTimeOffset? PausedUntil
    {
        get
        {
            lock (_stateLock)
            {
                return _pausedUntil is { } until && until > _time.GetUtcNow() ? until : null;
            }
        }
    }

    /// <summary>Carpetas que se están vigilando de verdad.</summary>
    public IReadOnlyList<string> WatchedFolders
    {
        get
        {
            lock (_stateLock)
            {
                return _watched;
            }
        }
    }

    /// <summary>Carpetas pedidas que no existían al activar.</summary>
    public IReadOnlyList<string> MissingFolders
    {
        get
        {
            lock (_stateLock)
            {
                return _missing;
            }
        }
    }

    /// <summary>Archivos en cola (incluye los que esperan un reintento).</summary>
    public int QueueLength
    {
        get
        {
            var s = _session;
            if (s is null)
            {
                return 0;
            }
            lock (s.Gate)
            {
                return s.Pending.Count;
            }
        }
    }

    /// <summary>Contadores desde la última activación.</summary>
    public RealTimeCounters Counters => _session?.Totals() ?? new RealTimeCounters(0, 0, 0, 0, 0);

    /// <summary>Cada cambio de estado, motivo o pausa. Se lanza fuera de los bloqueos, desde cualquier hilo.</summary>
    public event EventHandler<RealTimeStateChangedEventArgs>? StateChanged;

    /// <summary>Amenaza encontrada (con el resultado real de la cuarentena).</summary>
    public event EventHandler<RealTimeThreatEventArgs>? ThreatFound;

    /// <summary>Avisos que no cambian el estado (carpeta que falta, cola llena, avisos perdidos).</summary>
    public event EventHandler<RealTimeWarningEventArgs>? Warning;

    /// <summary>
    /// Activa (o reactiva con la configuración nueva). Siempre empieza de cero, también si ya estaba activo o en
    /// Error. Vuelve cuando los vigilantes están puestos; el motor se prepara en segundo plano (Starting → Active,
    /// o Error con motivo mientras los archivos se siguen encolando). No lanza por carpetas o motor: lo refleja en
    /// <see cref="State"/>.
    /// </summary>
    public async Task StartAsync(RealTimeConfig config, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(config);
        await _lifecycle.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Lo que esperaba en la cola de la sesión anterior (calma, reintento o pausa) pasa a la nueva, filtrado por
            // las reglas nuevas: reiniciar por un cambio de ajustes no puede dejar archivos sin revisar.
            List<string> carried = [];
            if (_session is { } previous)
            {
                lock (previous.Gate)
                {
                    carried = [.. previous.Pending.Keys];
                }
            }
            await StopCoreAsync().ConfigureAwait(false);
            SetState(RealTimeState.Starting, null);

            var session = new Session(config, BuildMatcher(config), _pathComparer, _time.GetUtcNow());
            session.Log = TryCreateLog();
            session.Write($"Activación: nivel={config.Level} cuarentena={config.AutoQuarantine || session.Rules.AutoQuarantine}");

            var plan = RealTimeFolders.Resolve(config.Folders);
            foreach (var missing in plan.Missing)
            {
                session.Write("Carpeta inexistente, no se vigila: " + missing);
                RaiseWarning(session, RealTimeWarningKind.FolderMissing, Strings.Format("RealTimeFolderMissing", missing));
            }

            var watched = new List<string>();
            var failures = new List<string>();
            foreach (var folder in plan.Existing)
            {
                var error = TryWatch(session, folder);
                if (error is null)
                {
                    watched.Add(folder);
                    session.Write("Vigilando: " + folder);
                }
                else
                {
                    failures.Add(error);
                    session.Write(error);
                }
            }

            lock (_stateLock)
            {
                _watched = watched;
                _missing = plan.Missing;
            }

            if (watched.Count == 0)
            {
                var reason = failures.Count > 0
                    ? failures[0]
                    : Strings.Format("RealTimeNoFolders", string.Join(", ", config.Folders));
                session.Write("Sin carpetas que vigilar: " + reason);
                session.Dispose();
                SetState(RealTimeState.Error, reason);
                return;
            }

            if (failures.Count > 0)
            {
                // Algunas carpetas sí: se sigue, pero el estado lo dice.
                SetState(RealTimeState.Error, failures[0]);
            }
            _session = session;
            foreach (var path in carried)
            {
                if (File.Exists(path))
                {
                    Enqueue(session, path, isNew: true);
                }
            }
            if (carried.Count > 0)
            {
                session.Write($"Pendientes de la sesión anterior: {carried.Count}");
            }
            session.Loop = Task.Run(() => RunLoopAsync(session));
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>Apaga: quita los vigilantes, vacía la cola y guarda el resumen pendiente.</summary>
    public async Task StopAsync()
    {
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            await StopCoreAsync().ConfigureAwait(false);
            lock (_stateLock)
            {
                _watched = [];
                _missing = [];
                _pausedUntil = null;
            }
            SetState(RealTimeState.Off, null);
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    /// <summary>
    /// Pausa los análisis durante <paramref name="duration"/> ("Pausar 1 h"). Los cambios se siguen anotando y se
    /// analizan al terminar la pausa, así nada de lo descargado entretanto se queda sin revisar.
    /// </summary>
    public void PauseFor(TimeSpan duration)
    {
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(duration, TimeSpan.Zero);
        var until = _time.GetUtcNow() + duration;
        lock (_stateLock)
        {
            _pausedUntil = until;
        }
        _session?.Write("Pausa hasta " + until.ToString("O", CultureInfo.InvariantCulture));
        RaiseStateChanged();
        _session?.Signal();
    }

    /// <summary>Termina la pausa antes de tiempo.</summary>
    public void Resume()
    {
        lock (_stateLock)
        {
            if (_pausedUntil is null)
            {
                return;
            }
            _pausedUntil = null;
        }
        _session?.Write("Pausa terminada");
        RaiseStateChanged();
        _session?.Signal();
    }

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
        {
            return;
        }
        await StopAsync().ConfigureAwait(false);
        _disposed = true;
        _lifecycle.Dispose();
    }

    // ---- Diagnóstico para pruebas ----

    /// <summary>Simula un error del vigilante de <paramref name="folder"/> (p. ej. desborde del buffer).</summary>
    internal void SimulateWatcherError(string folder, Exception error)
    {
        if (_session is { } s)
        {
            OnWatcherError(s, folder, error);
        }
    }

    internal bool IsPending(string path) => PendingInfo(path) is not null;

    /// <summary>Momento previsto y reintentos de una ruta en cola, o null.</summary>
    internal (DateTimeOffset Due, int Attempts)? PendingInfo(string path)
    {
        var s = _session;
        if (s is null)
        {
            return null;
        }
        lock (s.Gate)
        {
            return s.Pending.TryGetValue(path, out var item) ? (item.Due, item.Attempts) : null;
        }
    }

    // ---- Vigilantes ----

    private ExclusionMatcher BuildMatcher(RealTimeConfig config) => new(config.Exclusions, _env.AlwaysExcluded);

    /// <returns>null si quedó vigilando; si no, el motivo (texto para el usuario).</returns>
    private string? TryWatch(Session session, string folder)
    {
        FileSystemWatcher? watcher = null;
        try
        {
            watcher = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                InternalBufferSize = WatcherBufferSize,
                NotifyFilter = NotifyFilters.FileName | NotifyFilters.DirectoryName | NotifyFilters.LastWrite | NotifyFilters.Size,
            };
            watcher.Created += (_, e) => OnNew(session, e.FullPath);
            watcher.Changed += (_, e) => OnChanged(session, e.FullPath);
            watcher.Renamed += (_, e) => OnRenamed(session, e.OldFullPath, e.FullPath);
            watcher.Error += (_, e) => OnWatcherError(session, folder, e.GetException());
            watcher.EnableRaisingEvents = true;
            session.Watchers.Add(watcher);
            return null;
        }
        catch (Exception ex) when (ex is IOException or ArgumentException or UnauthorizedAccessException or PlatformNotSupportedException)
        {
            watcher?.Dispose();
            var message = Strings.Format("RealTimeWatchFailed", folder, ex.Message);
            if (OperatingSystem.IsLinux())
            {
                // inotify: lo típico es agotar max_user_watches.
                message += " " + Strings.Get("RealTimeInotifyHint");
            }
            return message;
        }
    }

    private void OnNew(Session s, string path)
    {
        if (s.IsStopped)
        {
            return;
        }
        if (Directory.Exists(path))
        {
            // Una carpeta movida o copiada entera solo avisa de ella misma: se encola su contenido.
            _ = Task.Run(() => EnqueueTree(s, path, newerThan: null));
            return;
        }
        Enqueue(s, path, isNew: true);
    }

    private void OnChanged(Session s, string path)
    {
        if (!s.IsStopped)
        {
            Enqueue(s, path, isNew: false);
        }
    }

    private void OnRenamed(Session s, string oldPath, string newPath)
    {
        if (s.IsStopped)
        {
            return;
        }
        lock (s.Gate)
        {
            // El temporal (o el nombre viejo) ya no existe con ese nombre.
            s.Pending.Remove(oldPath);
        }
        OnNew(s, newPath);
    }

    private void OnWatcherError(Session s, string folder, Exception? error)
    {
        if (s.IsStopped)
        {
            return;
        }
        if (error is InternalBufferOverflowException)
        {
            s.Write("Desborde del buffer en " + folder + ": se reanaliza lo reciente");
            RaiseWarning(s, RealTimeWarningKind.BufferOverflow, Strings.Format("RealTimeBufferOverflow", folder));
            var since = _time.GetUtcNow() - _timings.RecentWindow;
            _ = Task.Run(() => EnqueueTree(s, folder, since));
            return;
        }
        var message = error?.Message ?? "?";
        s.Write($"Error del vigilante de {folder}: {message}");
        SetState(RealTimeState.Error, Strings.Format("RealTimeWatcherError", folder, message));
    }

    /// <summary>Encola los archivos de una carpeta (todos, o solo los cambiados desde <paramref name="newerThan"/>).</summary>
    private void EnqueueTree(Session s, string root, DateTimeOffset? newerThan)
    {
        try
        {
            var enumerator = new FileEnumerator(s.Matcher);
            foreach (var entry in enumerator.Enumerate([root], null, s.Token))
            {
                if (newerThan is { } since && !ChangedSince(entry.Path, since))
                {
                    continue;
                }
                Enqueue(s, entry.Path, isNew: true);
            }
        }
        catch (OperationCanceledException)
        {
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            s.Write($"No se pudo recorrer {root}: {ex.Message}");
        }
    }

    private static bool ChangedSince(string path, DateTimeOffset since)
    {
        try
        {
            // Una copia conserva la fecha de modificación del original; la de creación es la de la copia.
            var info = new FileInfo(path);
            var latest = info.LastWriteTimeUtc > info.CreationTimeUtc ? info.LastWriteTimeUtc : info.CreationTimeUtc;
            return latest >= since.UtcDateTime;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    // ---- Cola ----

    private void Enqueue(Session s, string path, bool isNew)
    {
        if (!RealTimeRules.ShouldScan(path, s.Rules) || s.Matcher.IsExcluded(path) || IsRecentlyRestored(path))
        {
            return;
        }

        var warnQueueFull = false;
        lock (s.Gate)
        {
            var now = _time.GetUtcNow();
            var due = now + _timings.QuietPeriod;
            if (s.Pending.TryGetValue(path, out var item))
            {
                // Otra escritura: se reinicia la calma (sin adelantar una espera de reintento).
                if (due > item.Due)
                {
                    item.Due = due;
                }
            }
            else
            {
                var recent = s.RecentNew.TryGetValue(path, out var createdAt) && now - createdAt <= _timings.RecentWindow;
                if (!isNew && !s.Rules.RescanOnModify && !recent)
                {
                    return;
                }
                if (s.Pending.Count >= _timings.MaxQueue)
                {
                    s.Dropped++;
                    warnQueueFull = !s.QueueFullWarned;
                    s.QueueFullWarned = true;
                }
                else
                {
                    s.Pending[path] = new PendingItem(due);
                }
            }

            if (isNew)
            {
                s.RecentNew[path] = now;
                if (s.RecentNew.Count > _timings.MaxQueue * 2)
                {
                    PruneRecent(s, now);
                }
            }
        }

        if (warnQueueFull)
        {
            s.Write($"Cola llena ({_timings.MaxQueue}): se descartan archivos nuevos hasta que baje");
            RaiseWarning(s, RealTimeWarningKind.QueueFull, Strings.Format("RealTimeQueueFull", _timings.MaxQueue));
        }
        s.Signal();
    }

    private void PruneRecent(Session s, DateTimeOffset now)
    {
        foreach (var key in s.RecentNew.Where(kv => now - kv.Value > _timings.RecentWindow).Select(kv => kv.Key).ToList())
        {
            s.RecentNew.Remove(key);
        }
    }

    // ---- Bucle de análisis ----

    private async Task RunLoopAsync(Session s)
    {
        var token = s.Token;
        try
        {
            while (!token.IsCancellationRequested)
            {
                var signal = s.SignalTask;
                var now = _time.GetUtcNow();
                if (ClearExpiredPause(now))
                {
                    s.Write("Pausa terminada");
                    RaiseStateChanged();
                }

                if (s.Scanner is null && now >= s.NextEngineAttempt)
                {
                    await PrepareEngineAsync(s, token).ConfigureAwait(false);
                    now = _time.GetUtcNow();
                }

                FlushSummaryIfDue(s, now);

                string? path = null;
                PendingItem? item = null;
                var wake = s.SummaryEnd(_timings.SummaryPeriod);
                var pausedUntil = PausedUntil;
                lock (s.Gate)
                {
                    if (pausedUntil is { } until)
                    {
                        wake = Min(wake, until);
                    }
                    else if (s.Scanner is null)
                    {
                        wake = Min(wake, s.NextEngineAttempt);
                    }
                    else
                    {
                        foreach (var (key, value) in s.Pending)
                        {
                            if (value.Due <= now && (item is null || value.Due < item.Due))
                            {
                                path = key;
                                item = value;
                            }
                            else if (value.Due > now)
                            {
                                wake = Min(wake, value.Due);
                            }
                        }
                        if (path is not null)
                        {
                            s.Pending.Remove(path);
                            if (s.Pending.Count < _timings.MaxQueue / 2)
                            {
                                s.QueueFullWarned = false;
                            }
                        }
                    }
                }

                if (path is not null && item is not null)
                {
                    await ProcessAsync(s, path, item, token).ConfigureAwait(false);
                    continue;
                }

                await WaitAsync(signal, wake, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            // Un fallo inesperado no debe dejar el interruptor diciendo "activo".
            s.Write("Fallo del bucle de análisis: " + ex);
            SetState(RealTimeState.Error, ex.Message);
        }
    }

    private async Task WaitAsync(Task signal, DateTimeOffset? wake, CancellationToken token)
    {
        if (wake is null)
        {
            await signal.WaitAsync(token).ConfigureAwait(false);
            return;
        }
        var delay = wake.Value - _time.GetUtcNow();
        if (delay <= TimeSpan.Zero)
        {
            return;
        }
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(token);
        var timer = Task.Delay(delay, _time, cts.Token);
        await Task.WhenAny(signal, timer).ConfigureAwait(false);
        await cts.CancelAsync().ConfigureAwait(false);
        token.ThrowIfCancellationRequested();
    }

    private async Task PrepareEngineAsync(Session s, CancellationToken token)
    {
        try
        {
            var factory = await _env.Scanners.PrepareAsync(token).ConfigureAwait(false);
            s.Scanner = factory();
            s.Write("Motor listo");
            if (State != RealTimeState.Error || s.EngineFailed)
            {
                s.EngineFailed = false;
                SetState(RealTimeState.Active, null);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            var firstLine = ex.Message.Split('\n', 2)[0].Trim();
            s.NextEngineAttempt = _time.GetUtcNow() + _timings.EngineRetryDelay;
            s.EngineFailed = true;
            s.Write("Motor no disponible (se reintenta y se sigue encolando): " + ex.Message);
            SetState(RealTimeState.Error, Strings.Format("RealTimeEngineFailed", firstLine));
        }
    }

    private async Task ProcessAsync(Session s, string path, PendingItem item, CancellationToken token)
    {
        if (IsRecentlyRestored(path))
        {
            s.Write("Restaurado por el usuario, no se vuelve a analizar por ahora: " + path);
            return;
        }
        FileInfo info;
        try
        {
            info = new FileInfo(path);
            if (!info.Exists)
            {
                if (!Directory.Exists(path))
                {
                    Gone(s, path);
                }
                return;
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            Fail(s, path, ex.Message);
            return;
        }

        if (info.Length == 0)
        {
            // Vacío (p. ej. el marcador que crea Firefox antes de renombrar la descarga): no hay nada que analizar.
            return;
        }
        var max = (long)Math.Max(1, s.Config.MaxFileSizeMb) * Mb;
        if (info.Length > max)
        {
            s.Count(c => c.Skipped++, _time.GetUtcNow(), _timings.SummaryPeriod);
            s.Write($"SKIPPED {path}: {Strings.Format("ScanSkippedTooBig", s.Config.MaxFileSizeMb)}");
            return;
        }

        switch (Probe(path))
        {
            case ProbeResult.Gone:
                Gone(s, path);
                return;
            case ProbeResult.Locked:
                Retry(s, path, item, "bloqueado por otro proceso");
                return;
            case ProbeResult.Denied:
                Fail(s, path, Strings.Get("RealTimeAccessDenied"));
                return;
        }

        ScanReply reply;
        try
        {
            reply = await s.Scanner!.ScanAsync(path, token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or TimeoutException
            or ObjectDisposedException or InvalidOperationException)
        {
            // clamd se cayó o no responde: se vuelve a preparar (lo arranca de nuevo) y el archivo espera.
            s.Write($"Fallo del motor con {path}: {ex.Message}");
            s.Scanner = null;
            s.NextEngineAttempt = _time.GetUtcNow();
            Retry(s, path, item, ex.Message);
            return;
        }

        var now = _time.GetUtcNow();
        switch (reply)
        {
            case ScanReply.Clean:
                s.Count(c => c.Scanned++, now, _timings.SummaryPeriod);
                break;
            case ScanReply.Infected infected:
                s.Count(c =>
                {
                    c.Scanned++;
                    c.Threats++;
                }, now, _timings.SummaryPeriod);
                await HandleDetectionAsync(s, path, infected.Signature).ConfigureAwait(false);
                break;
            case ScanReply.LimitsExceeded limits:
                s.Count(c => c.Skipped++, now, _timings.SummaryPeriod);
                s.Write($"SKIPPED {path}: {limits.Signature}");
                break;
            case ScanReply.Error error:
                if (!File.Exists(path))
                {
                    Gone(s, path);
                }
                else
                {
                    Retry(s, path, item, error.Message);
                }
                break;
        }
    }

    private enum ProbeResult
    {
        Ok,
        Gone,
        Locked,
        Denied,
    }

    /// <summary>
    /// Comprueba que se puede leer sin estorbar a quien lo escribe. Si el autor lo tiene en exclusiva (descarga o
    /// copia en curso) falla con IOException: se reintenta más tarde.
    /// </summary>
    private static ProbeResult Probe(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.None);
            return ProbeResult.Ok;
        }
        catch (Exception ex) when (ex is FileNotFoundException or DirectoryNotFoundException)
        {
            return ProbeResult.Gone;
        }
        catch (UnauthorizedAccessException)
        {
            // También sale si el archivo está pendiente de borrado (Defender lo está quitando).
            return File.Exists(path) ? ProbeResult.Denied : ProbeResult.Gone;
        }
        catch (IOException)
        {
            return File.Exists(path) ? ProbeResult.Locked : ProbeResult.Gone;
        }
    }

    private void Retry(Session s, string path, PendingItem item, string reason)
    {
        var attempts = item.Attempts + 1;
        if (attempts > _timings.MaxRetries)
        {
            Fail(s, path, Strings.Format("RealTimeRetriesExhausted", _timings.MaxRetries, reason));
            return;
        }
        var delay = _timings.RetryBaseDelay * Math.Pow(2, attempts - 1);
        var due = _time.GetUtcNow() + delay;
        lock (s.Gate)
        {
            if (s.Pending.TryGetValue(path, out var existing))
            {
                // Llegó otro aviso mientras se analizaba: se conservan los intentos y la espera más larga.
                existing.Attempts = Math.Max(existing.Attempts, attempts);
                if (due > existing.Due)
                {
                    existing.Due = due;
                }
            }
            else
            {
                s.Pending[path] = new PendingItem(due) { Attempts = attempts };
            }
        }
        s.Write($"Reintento {attempts}/{_timings.MaxRetries} de {path} en {delay.TotalSeconds:0.#} s: {reason}");
    }

    private void Gone(Session s, string path)
    {
        // Lo normal es que otro antivirus lo haya borrado o que fuera temporal: no es un error.
        s.Count(c => c.Gone++, _time.GetUtcNow(), _timings.SummaryPeriod);
        s.Write("Desapareció antes de analizarlo (se ignora): " + path);
    }

    private void Fail(Session s, string path, string message)
    {
        s.Count(c => c.Errors++, _time.GetUtcNow(), _timings.SummaryPeriod);
        s.Write($"ERROR {path}: {message}");
    }

    // ---- Detecciones ----

    private async Task HandleDetectionAsync(Session s, string path, string signature)
    {
        s.Write($"FOUND {path}: {signature}");
        var wantQuarantine = s.Config.AutoQuarantine || s.Rules.AutoQuarantine;
        var key = path + "\n" + signature;
        if (!wantQuarantine)
        {
            lock (s.Gate)
            {
                // Sin cuarentena el archivo sigue ahí: cada escritura no debe repetir el aviso.
                if (!s.Notified.Add(key))
                {
                    s.Write("Ya avisado, no se repite: " + path);
                    return;
                }
            }
        }

        var quarantined = false;
        string? error = null;
        if (wantQuarantine)
        {
            if (_env.Quarantine is null)
            {
                error = Strings.Get("RealTimeQuarantineUnavailable");
            }
            else
            {
                try
                {
                    var result = await _env.Quarantine.QuarantineManyAsync([(path, signature)], s.Log?.Id).ConfigureAwait(false);
                    quarantined = result.Succeeded.Count > 0;
                    error = quarantined ? null : result.Failed.FirstOrDefault()?.Message ?? Strings.Get("RealTimeQuarantineUnavailable");
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
                {
                    error = ex.Message;
                }
            }
            s.Write(quarantined ? "CUARENTENA " + path : $"CUARENTENA FALLIDA {path}: {error}");
        }

        var details = new Dictionary<string, string>
        {
            [HistoryDetailKeys.ThreatName] = signature,
            [HistoryDetailKeys.Path] = path,
            ["quarantined"] = quarantined ? "true" : "false",
        };
        if (error is not null)
        {
            details[HistoryDetailKeys.ErrorMessage] = error;
        }
        TryAppendHistory(s, new HistoryEntry
        {
            Timestamp = _time.GetUtcNow(),
            Kind = HistoryKind.RealtimeDetection,
            Status = quarantined ? HistoryStatus.Success : error is not null ? HistoryStatus.Error : HistoryStatus.Warning,
            ScanType = HistoryScanType.Realtime,
            FilesScanned = 1,
            ThreatsFound = 1,
            Details = details,
            LogId = s.Log?.Id,
        });

        var args = new RealTimeThreatEventArgs(path, signature, quarantined, error);
        Raise(s, () => ThreatFound?.Invoke(this, args));
    }

    // ---- Resumen por periodo ----

    private void FlushSummaryIfDue(Session s, DateTimeOffset now)
    {
        if (s.TakeSummaryIfDue(now, _timings.SummaryPeriod) is { } bucket)
        {
            AppendSummary(s, bucket);
        }
    }

    private void AppendSummary(Session s, SummaryBucket bucket)
    {
        var end = bucket.Start + _timings.SummaryPeriod;
        var problems = bucket.Threats > 0 || bucket.Errors > 0 || bucket.Skipped > 0;
        TryAppendHistory(s, new HistoryEntry
        {
            Timestamp = bucket.Last,
            Kind = HistoryKind.RealtimeSummary,
            Status = problems ? HistoryStatus.Warning : HistoryStatus.Success,
            ScanType = HistoryScanType.Realtime,
            FilesScanned = bucket.Scanned,
            ThreatsFound = bucket.Threats,
            Skipped = bucket.Skipped,
            Errors = bucket.Errors,
            Details = new Dictionary<string, string>
            {
                ["periodStart"] = bucket.Start.ToString("O", CultureInfo.InvariantCulture),
                ["periodEnd"] = end.ToString("O", CultureInfo.InvariantCulture),
                ["gone"] = bucket.Gone.ToString(CultureInfo.InvariantCulture),
            },
            LogId = s.Log?.Id,
        });
        s.Write(string.Create(CultureInfo.InvariantCulture,
            $"Resumen {bucket.Start:O}: analizados={bucket.Scanned} amenazas={bucket.Threats} omitidos={bucket.Skipped} errores={bucket.Errors} desaparecidos={bucket.Gone}"));
    }

    private void TryAppendHistory(Session s, HistoryEntry entry)
    {
        try
        {
            _env.History.Append(entry);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            s.Write("No se pudo escribir el historial: " + ex.Message);
        }
    }

    // ---- Ciclo de vida ----

    private async Task StopCoreAsync()
    {
        var s = _session;
        _session = null;
        if (s is null)
        {
            return;
        }
        s.Stop();
        if (s.Loop is { } loop)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception ex)
            {
                s.Write("Fallo al detener: " + ex.Message);
            }
        }
        if (s.TakeSummary() is { } bucket)
        {
            AppendSummary(s, bucket);
        }
        var totals = s.Totals();
        s.Write($"Apagado. analizados={totals.Scanned} amenazas={totals.Threats} descartados por cola llena={s.Dropped}");
        s.Dispose();
    }

    private OperationLog? TryCreateLog()
    {
        try
        {
            return OperationLog.Create(_env.LogsDirectory, LogCategory);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException)
        {
            return null;
        }
    }

    private void SetState(RealTimeState state, string? reason)
    {
        lock (_stateLock)
        {
            if (_state == state && _reason == reason)
            {
                return;
            }
            _state = state;
            _reason = reason;
        }
        RaiseStateChanged();
    }

    private void RaiseStateChanged()
    {
        RealTimeStateChangedEventArgs args;
        lock (_stateLock)
        {
            args = new RealTimeStateChangedEventArgs(_state, _reason, _pausedUntil is { } u && u > _time.GetUtcNow() ? u : null);
        }
        Raise(_session, () => StateChanged?.Invoke(this, args));
    }

    private void RaiseWarning(Session s, RealTimeWarningKind kind, string message) =>
        Raise(s, () => Warning?.Invoke(this, new RealTimeWarningEventArgs(kind, message)));

    /// <summary>Un suscriptor con errores no debe tumbar la vigilancia.</summary>
    private static void Raise(Session? s, Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            s?.Write("Error en un suscriptor de eventos: " + ex.Message);
        }
    }

    private static DateTimeOffset? Min(DateTimeOffset? a, DateTimeOffset b) => a is { } x && x <= b ? x : b;

    private sealed class PendingItem(DateTimeOffset due)
    {
        public DateTimeOffset Due { get; set; } = due;

        public int Attempts { get; set; }
    }

    private sealed class SummaryBucket(DateTimeOffset start)
    {
        public DateTimeOffset Start { get; } = start;

        public DateTimeOffset Last { get; set; } = start;

        public int Scanned { get; set; }

        public int Threats { get; set; }

        public int Skipped { get; set; }

        public int Errors { get; set; }

        public int Gone { get; set; }

        public bool HasData => Scanned + Threats + Skipped + Errors + Gone > 0;
    }

    /// <summary>Todo lo de una activación. Al detenerla, sus vigilantes y su bucle dejan de influir.</summary>
    private sealed class Session : IDisposable
    {
        private readonly CancellationTokenSource _cts = new();
        private readonly object _summaryLock = new();
        private TaskCompletionSource _signal = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private SummaryBucket? _bucket;
        private int _scanned;
        private int _threats;
        private int _skipped;
        private int _errors;
        private int _gone;

        public Session(RealTimeConfig config, ExclusionMatcher matcher, StringComparer comparer, DateTimeOffset now)
        {
            Config = config;
            Rules = RealTimeRules.For(config.Level);
            Matcher = matcher;
            Pending = new Dictionary<string, PendingItem>(comparer);
            RecentNew = new Dictionary<string, DateTimeOffset>(comparer);
            Notified = new HashSet<string>(comparer);
            NextEngineAttempt = now;
        }

        public RealTimeConfig Config { get; }

        public RealTimeLevelRules Rules { get; }

        public ExclusionMatcher Matcher { get; }

        public object Gate { get; } = new();

        public Dictionary<string, PendingItem> Pending { get; }

        public Dictionary<string, DateTimeOffset> RecentNew { get; }

        public HashSet<string> Notified { get; }

        public List<FileSystemWatcher> Watchers { get; } = [];

        public OperationLog? Log { get; set; }

        public Task? Loop { get; set; }

        public IFileScanner? Scanner { get; set; }

        public DateTimeOffset NextEngineAttempt { get; set; }

        public bool EngineFailed { get; set; }

        public bool QueueFullWarned { get; set; }

        public int Dropped { get; set; }

        public CancellationToken Token => _cts.Token;

        public bool IsStopped => _cts.IsCancellationRequested;

        public Task SignalTask => Volatile.Read(ref _signal).Task;

        /// <summary>Despierta al bucle (nuevo archivo, pausa, etc.).</summary>
        public void Signal() =>
            Interlocked.Exchange(ref _signal, new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously)).TrySetResult();

        public void Count(Action<SummaryBucket> change, DateTimeOffset now, TimeSpan period)
        {
            lock (_summaryLock)
            {
                var start = PeriodStart(now, period);
                // El periodo viejo se guarda en el siguiente paso del bucle (TakeSummaryIfDue); aquí solo se abre uno nuevo
                // si no hay ninguno pendiente.
                _bucket ??= new SummaryBucket(start);
                var before = (_bucket.Scanned, _bucket.Threats, _bucket.Skipped, _bucket.Errors, _bucket.Gone);
                change(_bucket);
                _bucket.Last = now;
                _scanned += _bucket.Scanned - before.Scanned;
                _threats += _bucket.Threats - before.Threats;
                _skipped += _bucket.Skipped - before.Skipped;
                _errors += _bucket.Errors - before.Errors;
                _gone += _bucket.Gone - before.Gone;
            }
        }

        public DateTimeOffset? SummaryEnd(TimeSpan period)
        {
            lock (_summaryLock)
            {
                return _bucket is { HasData: true } b ? b.Start + period : null;
            }
        }

        public SummaryBucket? TakeSummaryIfDue(DateTimeOffset now, TimeSpan period)
        {
            lock (_summaryLock)
            {
                if (_bucket is not { HasData: true } b || now < b.Start + period)
                {
                    return null;
                }
                _bucket = null;
                return b;
            }
        }

        public SummaryBucket? TakeSummary()
        {
            lock (_summaryLock)
            {
                var b = _bucket;
                _bucket = null;
                return b is { HasData: true } ? b : null;
            }
        }

        public RealTimeCounters Totals()
        {
            lock (_summaryLock)
            {
                return new RealTimeCounters(_scanned, _threats, _skipped, _errors, _gone);
            }
        }

        public void Write(string message)
        {
            try
            {
                Log?.Write(message);
            }
            catch (ObjectDisposedException)
            {
                // Línea tardía tras cerrar el log: se descarta.
            }
            catch (IOException)
            {
            }
        }

        public void Stop()
        {
            _cts.Cancel();
            foreach (var watcher in Watchers)
            {
                watcher.EnableRaisingEvents = false;
                watcher.Dispose();
            }
            Watchers.Clear();
            lock (Gate)
            {
                Pending.Clear();
            }
            Signal();
        }

        public void Dispose()
        {
            if (!_cts.IsCancellationRequested)
            {
                Stop();
            }
            Log?.Dispose();
            _cts.Dispose();
        }

        private static DateTimeOffset PeriodStart(DateTimeOffset now, TimeSpan period)
        {
            var utc = now.ToUniversalTime();
            var ticks = utc.UtcTicks - (utc.UtcTicks % period.Ticks);
            return new DateTimeOffset(ticks, TimeSpan.Zero);
        }
    }
}
