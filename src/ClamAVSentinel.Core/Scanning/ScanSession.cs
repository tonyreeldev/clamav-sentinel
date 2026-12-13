using System.Diagnostics;
using System.Globalization;
using System.Runtime.ExceptionServices;
using System.Text;
using System.Threading.Channels;
using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Exclusions;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Logging;
using ClamAVSentinel.Core.Quarantine;

namespace ClamAVSentinel.Core.Scanning;

/// <summary>
/// Un análisis con su propio id. Eventos, progreso y resultado pertenecen a la sesión: tras <see cref="Cancel"/> no
/// se emite más progreso ni detecciones y el final es siempre Cancelled (en la versión anterior un análisis detenido
/// podía marcar como terminado al siguiente).
/// </summary>
public sealed class ScanSession
{
    /// <summary>Máximo de errores y omitidos que se guardan con detalle (el total se cuenta aparte).</summary>
    public const int MaxListedItems = 1000;

    /// <summary>Categoría del <see cref="OperationLog"/>.</summary>
    public const string LogCategory = "scan";

    private const long Mb = 1024 * 1024;

    private readonly ScanEnvironment _env;
    private readonly CancellationTokenSource _cts = new();
    private readonly PauseGate _pause = new();
    private readonly TaskCompletionSource<ScanResult> _completion = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _stateLock = new();
    private readonly object _listsLock = new();
    private readonly Stopwatch _active = new();
    private readonly List<ScanDetection> _detections = [];
    private readonly List<ScanSkip> _skips = [];
    private readonly List<ScanError> _errors = [];

    private ScanState _state = ScanState.Pending;
    private bool _cancelRequested;
    private bool _finalized;
    private int _started;
    private int _scanned;
    private int _skipped;
    private int _gone;

    /// <summary>Archivos que desaparecieron durante el análisis (no cuentan como error).</summary>
    public int Gone => Volatile.Read(ref _gone);
    private int _errorCount;
    private int _total = -1;
    private string? _currentFile;
    private long _lastProgress;
    private OperationLog? _log;

    public ScanSession(ScanRequest request, ScanEnvironment environment)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(environment);
        Request = request;
        _env = environment;
    }

    public Guid Id { get; } = Guid.NewGuid();

    public ScanRequest Request { get; }

    public ScanState State
    {
        get
        {
            lock (_stateLock)
            {
                return _state;
            }
        }
    }

    /// <summary>Pendiente, en curso o en pausa, y sin detención pedida.</summary>
    public bool IsActive
    {
        get
        {
            lock (_stateLock)
            {
                return !_cancelRequested && _state is ScanState.Pending or ScanState.Running or ScanState.Paused;
            }
        }
    }

    public ScanEngineKind Engine { get; private set; }

    public string? FallbackReason { get; private set; }

    /// <summary>Termina siempre con un resultado (nunca con excepción).</summary>
    public Task<ScanResult> Completion => _completion.Task;

    public ScanResult? Result => _completion.Task.IsCompletedSuccessfully ? _completion.Task.Result : null;

    public event EventHandler<ScanProgress>? ProgressChanged;

    public event EventHandler<ScanStateChangedEventArgs>? StateChanged;

    public event EventHandler<ScanDetectionEventArgs>? ThreatDetected;

    /// <summary>Una sola vez, al final, con el resultado (Completed, Cancelled o Failed).</summary>
    public event EventHandler<ScanResult>? Finished;

    /// <summary>Inicia el análisis en segundo plano (solo la primera llamada) y devuelve <see cref="Completion"/>.</summary>
    public Task<ScanResult> StartAsync()
    {
        if (Interlocked.Exchange(ref _started, 1) == 0)
        {
            _ = Task.Run(RunAsync);
        }
        return Completion;
    }

    /// <summary>Deja de repartir archivos; los que ya se están analizando terminan.</summary>
    public bool Pause()
    {
        lock (_stateLock)
        {
            if (_cancelRequested || _state != ScanState.Running)
            {
                return false;
            }
            _pause.Pause();
            _active.Stop();
            _state = ScanState.Paused;
        }
        RaiseState(ScanState.Paused);
        return true;
    }

    public bool Resume()
    {
        lock (_stateLock)
        {
            if (_cancelRequested || _state != ScanState.Paused)
            {
                return false;
            }
            _state = ScanState.Running;
            _active.Start();
            _pause.Resume();
        }
        RaiseState(ScanState.Running);
        return true;
    }

    /// <summary>Detiene el análisis. El resultado será Cancelled; sin efecto si ya terminó.</summary>
    public void Cancel()
    {
        lock (_stateLock)
        {
            if (_cancelRequested || _finalized)
            {
                return;
            }
            _cancelRequested = true;
            _state = ScanState.Cancelling;
            _active.Stop();
        }
        RaiseState(ScanState.Cancelling);
        _cts.Cancel();
    }

    public ScanProgress GetProgress()
    {
        ScanState state;
        TimeSpan elapsed;
        lock (_stateLock)
        {
            state = _state;
            elapsed = _active.Elapsed;
        }
        var scanned = Volatile.Read(ref _scanned);
        var skipped = Volatile.Read(ref _skipped);
        var total = Volatile.Read(ref _total);
        if (total < 0 && state == ScanState.Completed)
        {
            // Terminado antes que el conteo de fondo (análisis pequeño): el total es lo que se procesó.
            total = scanned + skipped + Volatile.Read(ref _errorCount);
        }
        int threats;
        lock (_listsLock)
        {
            threats = _detections.Count;
        }

        var rate = elapsed.TotalSeconds >= 0.5 ? scanned / elapsed.TotalSeconds : 0;
        TimeSpan? remaining = null;
        if (total >= 0 && rate > 0)
        {
            var left = Math.Max(0, total - scanned - skipped);
            remaining = TimeSpan.FromSeconds(left / rate);
        }
        return new ScanProgress(
            Id, state, Volatile.Read(ref _currentFile), scanned, total >= 0 ? total : null, rate, threats, skipped,
            Volatile.Read(ref _errorCount), elapsed, remaining);
    }

    private async Task RunAsync()
    {
        var startedAt = DateTimeOffset.UtcNow;
        var token = _cts.Token;
        string? failure = null;
        using var background = CancellationTokenSource.CreateLinkedTokenSource(token);
        try
        {
            _log = OperationLog.Create(_env.LogsDirectory, LogCategory);
            lock (_stateLock)
            {
                if (!_cancelRequested)
                {
                    _state = ScanState.Running;
                    _active.Start();
                }
            }
            RaiseState(ScanState.Running);

            _env.History.Append(new HistoryEntry
            {
                Kind = HistoryKind.ScanStarted,
                Status = HistoryStatus.Success,
                ScanType = Request.HistoryType,
                Details = new Dictionary<string, string> { ["sessionId"] = Id.ToString("D") },
                LogId = _log.Id,
            });

            var targets = _env.Targets.Resolve(Request);
            Log($"Análisis {Request.Type}{(Request.Scheduled ? " (programado)" : "")} {Id:D}");
            foreach (var root in targets.Roots)
            {
                Log(targets.LightRoots?.Contains(root) == true ? "Objetivo (solo archivos de riesgo de los últimos 30 días): " + root : "Objetivo: " + root);
            }

            var settings = _env.Settings;
            var matcher = new ExclusionMatcher(settings.Exclusions, _env.AlwaysExcluded);
            var enumerator = new FileEnumerator(matcher, targets.SkipDirectories, Request.Recursive, targets.LightRoots);
            StartCounting(enumerator, targets.Roots, background.Token);
            StartTicker(background.Token);

            token.ThrowIfCancellationRequested();
            var factory = await TryPrepareClamdAsync(token).ConfigureAwait(false);
            if (factory is not null)
            {
                Engine = ScanEngineKind.Clamd;
                Log("Motor: clamd");
                await RunWithClamdAsync(factory, enumerator, targets.Roots, token).ConfigureAwait(false);
            }
            else
            {
                Engine = ScanEngineKind.Clamscan;
                Log("Motor: clamscan (plan B). " + FallbackReason);
                failure = await RunWithClamscanAsync(enumerator, targets.Roots, token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            failure = ex.Message;
            RecordError(string.Empty, ex.Message);
        }
        finally
        {
            await background.CancelAsync().ConfigureAwait(false);
        }

        ScanState final;
        lock (_stateLock)
        {
            _finalized = true;
            _active.Stop();
            final = _cancelRequested ? ScanState.Cancelled : failure is not null ? ScanState.Failed : ScanState.Completed;
        }
        Volatile.Write(ref _currentFile, null);

        ScanResult result;
        try
        {
            result = await FinishAsync(final, failure, startedAt).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            // Nunca debe quedar "en curso": la sesión termina igual (como fallida) y libera el coordinador.
            final = ScanState.Failed;
            failure ??= ex.Message;
            result = await FinishAsync(final, failure, startedAt, skipQuarantine: true).ConfigureAwait(false);
        }

        lock (_stateLock)
        {
            _state = final;
        }
        RaiseState(final);
        Raise(() => Finished?.Invoke(this, result));
        _completion.TrySetResult(result);
    }

    private async Task<ScanResult> FinishAsync(ScanState final, string? failure, DateTimeOffset startedAt, bool skipQuarantine = false)
    {
        List<ScanDetection> detections;
        lock (_listsLock)
        {
            detections = [.. _detections];
        }

        BulkResult<QuarantineResult>? quarantine = null;
        // Al detener no se mueve nada: el usuario decide luego con la lista de detecciones.
        if (!skipQuarantine && final != ScanState.Cancelled && (Request.AutoQuarantine ?? _env.Settings.AutoQuarantine) && detections.Count > 0)
        {
            if (_env.Quarantine is null)
            {
                RecordError(string.Empty, Strings.Get("ScanQuarantineUnavailable"));
            }
            else
            {
                try
                {
                    quarantine = await _env.Quarantine.QuarantineManyAsync(
                        detections.Select(d => (d.Path, d.Signature)), _log?.Id).ConfigureAwait(false);
                    foreach (var ok in quarantine.Succeeded)
                    {
                        Log("CUARENTENA " + ok.Target);
                    }
                    foreach (var fail in quarantine.Failed)
                    {
                        Log($"CUARENTENA FALLIDA {fail.Target}: {fail.Message}");
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or TimeoutException)
                {
                    RecordError(string.Empty, ex.Message);
                }
            }
        }

        var scanned = Volatile.Read(ref _scanned);
        var skipped = Volatile.Read(ref _skipped);
        var errors = Volatile.Read(ref _errorCount);
        var status = final switch
        {
            ScanState.Cancelled => HistoryStatus.Cancelled,
            ScanState.Failed => HistoryStatus.Error,
            _ when detections.Count > 0 || skipped > 0 || errors > 0 => HistoryStatus.Warning,
            _ => HistoryStatus.Success,
        };

        Log(string.Create(CultureInfo.InvariantCulture,
            $"Resumen: estado={final} motor={Engine} analizados={scanned} amenazas={detections.Count} omitidos={skipped} errores={errors} ya_no_existen={Gone}"));
        if (failure is not null)
        {
            Log("Fallo: " + failure);
        }

        var details = new Dictionary<string, string>
        {
            ["sessionId"] = Id.ToString("D"),
            ["engine"] = Engine.ToString(),
            ["scanType"] = Request.Type.ToString(),
        };
        if (FallbackReason is not null)
        {
            details["fallbackReason"] = FallbackReason;
        }
        if (failure is not null)
        {
            details[HistoryDetailKeys.ErrorMessage] = failure;
        }

        try
        {
            _env.History.Append(new HistoryEntry
            {
                Kind = HistoryKind.ScanFinished,
                Status = status,
                ScanType = Request.HistoryType,
                FilesScanned = scanned,
                ThreatsFound = detections.Count,
                Skipped = skipped,
                Errors = errors,
                Details = details,
                LogId = _log?.Id,
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            Log("No se pudo escribir el historial: " + ex.Message);
        }

        var logId = _log?.Id;
        lock (_listsLock)
        {
            _log?.Dispose();
        }

        lock (_listsLock)
        {
            return new ScanResult
            {
                Id = Id,
                Request = Request,
                Engine = Engine,
                FallbackReason = FallbackReason,
                State = final,
                FailureMessage = failure,
                FilesScanned = scanned,
                Skipped = skipped,
                Errors = errors,
                Detections = detections,
                SkippedFiles = [.. _skips],
                ErrorList = [.. _errors],
                StartedAt = startedAt,
                FinishedAt = DateTimeOffset.UtcNow,
                LogId = logId,
                Quarantine = quarantine,
                Status = status,
            };
        }
    }

    /// <summary>Devuelve la fábrica de escáneres de clamd, o null (con el motivo) si hay que usar clamscan.</summary>
    private async Task<Func<IFileScanner>?> TryPrepareClamdAsync(CancellationToken token)
    {
        if (_env.Scanners is null || _env.Installation is { ClamdPath: null })
        {
            FallbackReason = Strings.Get("ScanFallbackNoClamd");
            return null;
        }
        try
        {
            return await _env.Scanners.PrepareAsync(token).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !token.IsCancellationRequested)
        {
            // ClamdStartException u otro fallo al arrancar: se sigue con clamscan y se dice por qué.
            var firstLine = ex.Message.Split('\n', 2)[0].Trim();
            FallbackReason = Strings.Format("ScanFallbackClamdFailed", firstLine);
            Log("clamd no disponible: " + ex.Message);
            return null;
        }
    }

    private async Task RunWithClamdAsync(
        Func<IFileScanner> factory, FileEnumerator enumerator, IReadOnlyList<string> roots, CancellationToken token)
    {
        var workers = Math.Clamp(_env.Settings.ScanConnections, 1, 64);
        var channel = Channel.CreateBounded<ScanFileEntry>(new BoundedChannelOptions(workers * 4)
        {
            SingleWriter = true,
            FullMode = BoundedChannelFullMode.Wait,
        });
        // Si una parte falla, se detienen las demás (sin esto los trabajadores seguirían hasta el final).
        using var phase = CancellationTokenSource.CreateLinkedTokenSource(token);
        var phaseToken = phase.Token;

        var producer = Task.Run(async () =>
        {
            try
            {
                foreach (var entry in enumerator.Enumerate(roots, RecordError, phaseToken, RecordSkip))
                {
                    await _pause.WaitAsync(phaseToken).ConfigureAwait(false);
                    if (!PreFilter(entry))
                    {
                        await channel.Writer.WriteAsync(entry, phaseToken).ConfigureAwait(false);
                    }
                }
                channel.Writer.TryComplete();
            }
            catch (Exception ex)
            {
                channel.Writer.TryComplete(ex);
                await phase.CancelAsync().ConfigureAwait(false);
                throw;
            }
        }, phaseToken);

        var tasks = new List<Task> { producer };
        for (var i = 0; i < workers; i++)
        {
            var scanner = factory();
            tasks.Add(Task.Run(async () =>
            {
                try
                {
                    await WorkerAsync(scanner, channel.Reader, phaseToken).ConfigureAwait(false);
                }
                catch
                {
                    await phase.CancelAsync().ConfigureAwait(false);
                    throw;
                }
            }, phaseToken));
        }

        try
        {
            await Task.WhenAll(tasks).ConfigureAwait(false);
        }
        catch
        {
            // Se relanza la causa real, no la cancelación en cadena de los demás.
            var real = tasks.Where(t => t.IsFaulted)
                .SelectMany(t => t.Exception!.InnerExceptions)
                .FirstOrDefault(e => e is not OperationCanceledException and not ChannelClosedException);
            if (real is not null && !token.IsCancellationRequested)
            {
                ExceptionDispatchInfo.Throw(real);
            }
            token.ThrowIfCancellationRequested();
            throw;
        }
    }

    private async Task WorkerAsync(IFileScanner scanner, ChannelReader<ScanFileEntry> reader, CancellationToken token)
    {
        while (await reader.WaitToReadAsync(token).ConfigureAwait(false))
        {
            if (!reader.TryRead(out var entry))
            {
                continue;
            }
            // En pausa el archivo tomado espera aquí: no se envía nada nuevo a clamd.
            await _pause.WaitAsync(token).ConfigureAwait(false);
            Volatile.Write(ref _currentFile, entry.Path);

            ScanReply reply;
            try
            {
                reply = await scanner.ScanAsync(entry.Path, token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is System.Net.Sockets.SocketException or IOException or TimeoutException or ArgumentException)
            {
                reply = new ScanReply.Error(ex.Message);
            }
            Record(entry.Path, reply);
        }
    }

    /// <returns>Mensaje de fallo general, o null si clamscan terminó bien (0 o 1).</returns>
    private async Task<string?> RunWithClamscanAsync(FileEnumerator enumerator, IReadOnlyList<string> roots, CancellationToken token)
    {
        if (_env.Installation?.ClamscanPath is not { Length: > 0 } clamscan || _env.ProcessRunner is null)
        {
            return Strings.Get("ScanNoEngine");
        }

        Directory.CreateDirectory(_env.WorkDirectory);
        var listPath = Path.Combine(_env.WorkDirectory, $"scan-{Id:N}.list");
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        var listed = new HashSet<string>(comparer);
        try
        {
            await using (var writer = new StreamWriter(listPath, false, new UTF8Encoding(false)))
            {
                foreach (var entry in enumerator.Enumerate(roots, RecordError, token, RecordSkip))
                {
                    await _pause.WaitAsync(token).ConfigureAwait(false);
                    if (PreFilter(entry))
                    {
                        continue;
                    }
                    if (entry.Path.AsSpan().IndexOfAny('\r', '\n') >= 0)
                    {
                        RecordError(entry.Path, Strings.Get("ScanPathNewline"));
                        continue;
                    }
                    if (listed.Add(entry.Path))
                    {
                        await writer.WriteAsync(entry.Path + "\n").ConfigureAwait(false);
                    }
                }
            }

            if (listed.Count == 0)
            {
                return null;
            }

            // Rutas que no cuentan como analizadas (error u omitidas por límite).
            var notScanned = new HashSet<string>(comparer);
            var found = 0;
            void OnLine(string line)
            {
                var parsed = ClamscanFallback.ParseLine(line, listed.Contains);
                switch (parsed.Kind)
                {
                    case ClamscanLineKind.Found when ClamscanFallback.IsLimitsExceeded(parsed.Text):
                        lock (notScanned)
                        {
                            notScanned.Add(parsed.Path);
                        }
                        RecordSkip(parsed.Path, parsed.Text);
                        break;
                    case ClamscanLineKind.Found:
                        Interlocked.Increment(ref found);
                        RecordDetection(parsed.Path, parsed.Text);
                        break;
                    case ClamscanLineKind.Error:
                        if (parsed.Path.Length > 0)
                        {
                            lock (notScanned)
                            {
                                notScanned.Add(parsed.Path);
                            }
                        }
                        RecordError(parsed.Path, parsed.Text);
                        break;
                    default:
                        if (parsed.Text.Length > 0)
                        {
                            Log("clamscan: " + parsed.Text);
                        }
                        break;
                }
            }

            var result = await _env.ProcessRunner.RunAsync(
                new ProcessRequest(clamscan, ClamscanFallback.BuildArguments(listPath, _env.Settings, _env.DatabaseDirectory))
                {
                    WorkingDirectory = _env.WorkDirectory,
                    OnStdout = OnLine,
                    OnStderr = OnLine,
                },
                token).ConfigureAwait(false);

            token.ThrowIfCancellationRequested();
            int notScannedCount;
            lock (notScanned)
            {
                notScannedCount = notScanned.Count(listed.Contains);
            }
            Interlocked.Add(ref _scanned, Math.Max(0, listed.Count - notScannedCount));

            if (result.TimedOut || result.ExitCode is not (ClamscanFallback.ExitClean or ClamscanFallback.ExitFound))
            {
                // Código 2 (u otro): NUNCA se da por limpio.
                var message = Strings.Format("ScanClamscanExitError", result.ExitCode);
                RecordError(string.Empty, message);
                return message;
            }
            if (result.ExitCode == ClamscanFallback.ExitFound && Volatile.Read(ref found) == 0)
            {
                var message = Strings.Get("ScanClamscanUnparsed");
                RecordError(string.Empty, message);
                return message;
            }
            return null;
        }
        finally
        {
            try
            {
                File.Delete(listPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    /// <summary>true si el archivo no se envía (solo en la nube o sobre el límite): queda como omitido, nunca limpio.</summary>
    private bool PreFilter(ScanFileEntry entry)
    {
        if (entry.IsCloudPlaceholder)
        {
            RecordSkip(entry.Path, Strings.Get("ScanSkippedCloud"));
            return true;
        }
        var max = (long)Math.Max(1, _env.Settings.MaxFileSizeMb) * Mb;
        if (entry.Length > max)
        {
            RecordSkip(entry.Path, Strings.Format("ScanSkippedTooBig", _env.Settings.MaxFileSizeMb));
            return true;
        }
        return false;
    }

    private void Record(string path, ScanReply reply)
    {
        switch (reply)
        {
            case ScanReply.Clean:
                Interlocked.Increment(ref _scanned);
                break;
            case ScanReply.Infected infected:
                Interlocked.Increment(ref _scanned);
                RecordDetection(path, infected.Signature);
                break;
            case ScanReply.LimitsExceeded limits:
                RecordSkip(path, limits.Signature);
                break;
            case ScanReply.Error error:
                RecordError(path, error.Message);
                break;
        }
        MaybeRaiseProgress();
    }

    private void RecordDetection(string path, string signature)
    {
        var detection = new ScanDetection(path, signature, ThreatSeverity.FromSignature(signature));
        lock (_listsLock)
        {
            _detections.Add(detection);
        }
        Log($"FOUND {path}: {signature}");
        if (!IsCancelRequested)
        {
            Raise(() => ThreatDetected?.Invoke(this, new ScanDetectionEventArgs(Id, detection)));
        }
    }

    private void RecordSkip(string path, string reason)
    {
        Interlocked.Increment(ref _skipped);
        lock (_listsLock)
        {
            if (_skips.Count < MaxListedItems)
            {
                _skips.Add(new ScanSkip(path, reason));
            }
        }
        Log($"SKIPPED {path}: {reason}");
    }

    private void RecordError(string path, string message)
    {
        // Un archivo que otro programa borró mientras se recorría (temporales) no es un error: ya no hay nada que revisar.
        // Una ruta elegida que no existe sí lo es (ScanPathNotFound).
        if (path.Length > 0 && message != Strings.Get("ScanPathNotFound") && !File.Exists(path) && !Directory.Exists(path))
        {
            Interlocked.Increment(ref _gone);
            Log($"YA NO EXISTE {path}");
            return;
        }
        Interlocked.Increment(ref _errorCount);
        lock (_listsLock)
        {
            if (_errors.Count < MaxListedItems)
            {
                _errors.Add(new ScanError(path, message));
            }
        }
        Log(path.Length > 0 ? $"ERROR {path}: {message}" : "ERROR " + message);
    }

    private void Log(string message)
    {
        try
        {
            _log?.Write(message);
        }
        catch (ObjectDisposedException)
        {
            // Línea tardía tras cerrar el log: se descarta.
        }
        catch (IOException)
        {
        }
    }

    private bool IsCancelRequested
    {
        get
        {
            lock (_stateLock)
            {
                return _cancelRequested;
            }
        }
    }

    /// <summary>Cuenta el total en segundo plano sin frenar el análisis; null hasta que termina.</summary>
    private void StartCounting(FileEnumerator enumerator, IReadOnlyList<string> roots, CancellationToken token)
    {
        _ = Task.Run(() =>
        {
            try
            {
                var count = 0;
                foreach (var _ in enumerator.Enumerate(roots, null, token))
                {
                    count++;
                }
                Volatile.Write(ref _total, count);
                MaybeRaiseProgress(force: true);
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    /// <summary>Progreso periódico aunque no termine ningún archivo (uno grande o clamscan en curso).</summary>
    private void StartTicker(CancellationToken token)
    {
        _ = Task.Run(async () =>
        {
            try
            {
                using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
                while (await timer.WaitForNextTickAsync(token).ConfigureAwait(false))
                {
                    MaybeRaiseProgress(force: true);
                }
            }
            catch (OperationCanceledException)
            {
            }
        }, token);
    }

    private void MaybeRaiseProgress(bool force = false)
    {
        if (IsCancelRequested || ProgressChanged is null)
        {
            return;
        }
        var now = Stopwatch.GetTimestamp();
        var last = Interlocked.Read(ref _lastProgress);
        if (!force && last != 0 && Stopwatch.GetElapsedTime(last, now) < _env.ProgressInterval)
        {
            return;
        }
        if (Interlocked.CompareExchange(ref _lastProgress, now, last) != last)
        {
            return;
        }
        var progress = GetProgress();
        Raise(() => ProgressChanged?.Invoke(this, progress));
    }

    private void RaiseState(ScanState state)
    {
        // Tras detener solo se anuncian Cancelling y Cancelled.
        if (IsCancelRequested && state is not (ScanState.Cancelling or ScanState.Cancelled))
        {
            return;
        }
        Raise(() => StateChanged?.Invoke(this, new ScanStateChangedEventArgs(Id, state)));
        MaybeRaiseProgress(force: true);
    }

    /// <summary>Un suscriptor con errores no debe tumbar el análisis.</summary>
    private void Raise(Action action)
    {
        try
        {
            action();
        }
        catch (Exception ex)
        {
            Log("Error en un suscriptor de eventos: " + ex.Message);
        }
    }
}
