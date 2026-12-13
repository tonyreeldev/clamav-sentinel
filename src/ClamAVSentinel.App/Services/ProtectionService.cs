using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Removable;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Core.Startup;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Protección continua de la app abierta (o en la bandeja): decide el modo (complemento o suite), vigila el antivirus
/// del sistema, enciende el tiempo real y las unidades USB, mantiene el inicio con el sistema y las tareas
/// programadas del SO al día con los ajustes, y avisa con notificaciones. Todo se reaplica al cambiar los ajustes.
/// </summary>
public sealed class ProtectionService : IAsyncDisposable, IProtectionControl
{
    private readonly AppServices _services;
    private readonly INotifier _notifier;
    private readonly ProtectionMonitor _monitor;
    private readonly IStartupRegistration? _startup;
    private readonly ISchedulerBackend _scheduler;
    private readonly RemovableDriveWatcher _drives;
    private readonly string? _exePath;
    private readonly SemaphoreSlim _apply = new(1, 1);
    // Las unidades USB se analizan de a una: una memoria con dos particiones (p. ej. Ventoy) llega como dos unidades.
    private readonly SemaphoreSlim _usbGate = new(1, 1);
    private readonly CancellationTokenSource _usbStop = new();
    private ScanSession? _usbSession;
    private AppSettings _applied;
    private bool _started;
    private bool _decided;
    private bool _disposed;

    public ProtectionService(
        AppServices services,
        INotifier notifier,
        IProtectionProbe probe,
        IStartupRegistration? startup,
        ISchedulerBackend scheduler,
        IMountedDriveSource? drives = null,
        string? exePath = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        _services = services;
        _notifier = notifier;
        _startup = startup;
        _scheduler = scheduler;
        _exePath = exePath ?? Environment.ProcessPath;
        _applied = services.Settings.Current;

        _monitor = new ProtectionMonitor(probe);
        _monitor.StatusChanged += (_, e) => _ = OnProtectionStatusAsync(e.Current);
        _monitor.ProtectionLost += (_, e) => OnProtectionLost(e.ProductNames);
        _monitor.ProtectionRestored += (_, e) => OnProtectionRestored(e.ProductNames);

        RealTime = new RealTimeGuard(RealTimeEnvironment.Create(
            services.Paths, services.History, new EngineScannerProvider(services.Engine), services.Quarantine));
        RealTime.StateChanged += (_, _) => Raise();
        RealTime.ThreatFound += (_, e) => OnRealTimeThreat(e);
        services.Quarantine.Restored += (_, paths) => RealTime.IgnoreRestored(paths);

        _drives = new RemovableDriveWatcher(drives ?? new SystemMountedDriveSource());
        _drives.DriveArrived += (_, d) => _ = OnDriveArrivedAsync(d);

        services.Engine.Changed += (_, _) => Raise();
        services.Settings.Changed += (_, s) => _ = OnSettingsChangedAsync(s);
    }

    /// <summary>Cambió algo que se muestra (modo, antivirus, tiempo real, motor). Puede llegar desde cualquier hilo.</summary>
    public event EventHandler? Changed;

    public RealTimeGuard RealTime { get; }

    /// <summary>Último estado leído del antivirus del sistema; null hasta el primer sondeo.</summary>
    public ProtectionStatus? Status { get; private set; }

    /// <summary>Modo efectivo y por qué; null hasta el primer sondeo.</summary>
    public ProtectionModeDecision? Decision { get; private set; }

    /// <summary>El antivirus del sistema dejó de proteger y no ha vuelto (banner rojo e ícono rojo).</summary>
    public bool AntivirusLost { get; private set; }

    public TrayLevel TrayLevel => TrayStatus.Compute(new TrayInputs(
        AntivirusLost,
        _services.Settings.Current.RealTime.Enabled,
        RealTime.State,
        RealTime.PausedUntil is not null,
        _services.Engine.State,
        _services.Engine.Signatures.HasSignatures));

    /// <summary>Primer sondeo, modo, tiempo real, USB, inicio con el sistema y programador. No lanza.</summary>
    public async Task StartAsync()
    {
        if (_started)
            return;
        _started = true;
        var status = await _monitor.PollNowAsync();
        await ApplyDecisionAsync(status, initial: true);
        // El primer sondeo también dispara StatusChanged: hasta aquí se ignora para no activar el tiempo real dos veces.
        _decided = true;
        _monitor.Start();
        await ApplyAsync(_services.Settings.Current, force: true);
    }

    /// <summary>Notificación del SO si el usuario las tiene encendidas. Devuelve false si no se mostró.</summary>
    public bool Notify(AppNotification notification)
    {
        if (_disposed || !_services.Settings.Current.Notifications.Enabled)
            return false;
        return _notifier.Show(notification);
    }

    /// <summary>Corre un análisis programado en esta instancia (orden recibida de la tarea del SO). Devuelve el error o null.</summary>
    public async Task<string?> StartScheduledAsync(Guid id)
    {
        var request = ScheduledScans.Find(_services.Settings.Current, id, out var error, out var notFound);
        if (request is null)
        {
            if (notFound)
                _ = SyncSchedulesAsync(_services.Settings.Current);
            return error;
        }
        await _services.Engine.EnsureClamdAsync();
        var started = _services.Scans.TryStart(request);
        return started.Started ? null : started.Error;
    }

    /// <summary>"Reintentar" del panel: vuelve a activar el tiempo real con los ajustes actuales (siempre empieza de cero).</summary>
    public Task RetryRealTimeAsync() =>
        _services.Settings.Current.RealTime.Enabled ? RestartRealTimeAsync(_services.Settings.Current) : Task.CompletedTask;

    RealTimeState IProtectionControl.RealTimeState => RealTime.State;
    DateTimeOffset? IProtectionControl.RealTimePausedUntil => RealTime.PausedUntil;
    string? IProtectionControl.RealTimeReason => RealTime.Reason;
    IReadOnlyList<string> IProtectionControl.WatchedFolders => RealTime.WatchedFolders;
    IReadOnlyList<string> IProtectionControl.MissingFolders => RealTime.MissingFolders;
    RealTimeCounters IProtectionControl.RealTimeCounters => RealTime.Counters;
    int IProtectionControl.RealTimeQueueLength => RealTime.QueueLength;
    void IProtectionControl.PauseRealTime(TimeSpan duration) => RealTime.PauseFor(duration);
    void IProtectionControl.ResumeRealTime() => RealTime.Resume();

    /// <summary>Esta copia corre desde bin\Debug o bin\Release: no se registra al iniciar sesión.</summary>
    public bool IsDevelopment => _exePath is not null && IsDevelopmentBuild(_exePath);

    public async ValueTask DisposeAsync()
    {
        if (_disposed)
            return;
        _disposed = true;
        _usbStop.Cancel();
        _monitor.Dispose();
        _drives.Dispose();
        await RealTime.DisposeAsync();
    }

    // ---- Modo y antivirus del sistema ----

    private async Task OnProtectionStatusAsync(ProtectionStatus status)
    {
        if (_decided && !_disposed)
            await ApplyDecisionAsync(status, initial: false);
    }

    private async Task ApplyDecisionAsync(ProtectionStatus status, bool initial)
    {
        var settings = _services.Settings.Current;
        var decision = ProtectionModeResolver.Resolve(settings.ProtectionMode, status, OperatingSystem.IsMacOS());
        var modeChanged = Decision is not null && Decision.Mode != decision.Mode;
        Status = status;
        Decision = decision;
        Raise();

        // Los valores de suite (cuarentena automática y un análisis diario) se proponen una sola vez y solo al
        // arrancar o al elegir suite a mano: una caída pasajera del antivirus no cambia los ajustes del usuario.
        if (initial && decision.OffersSuiteDefaults && !settings.SuiteDefaultsApplied)
            _services.Settings.Update(s => ProtectionDefaults.ApplySuiteDefaults(s));

        if (modeChanged && !initial && settings.RealTime.Enabled)
            await RestartRealTimeAsync(settings);
    }

    private void OnProtectionLost(IReadOnlyList<string> products)
    {
        AntivirusLost = true;
        Raise();
        Notify(new AppNotification(
            Strings.Get("ProtectionLostTitle"),
            Strings.Format("ProtectionLostText", string.Join(", ", products)),
            NotificationSeverity.Warning));
    }

    private void OnProtectionRestored(IReadOnlyList<string> products)
    {
        AntivirusLost = false;
        Raise();
        if (!_services.Settings.Current.Notifications.ThreatsOnly)
        {
            Notify(new AppNotification(
                Strings.Get("ProtectionRestoredTitle"),
                Strings.Format("ProtectionRestoredText", string.Join(", ", products)),
                NotificationSeverity.Info));
        }
    }

    // ---- Ajustes ----

    private async Task OnSettingsChangedAsync(AppSettings settings)
    {
        if (!_started || _disposed)
            return;
        if (settings.ProtectionMode != _applied.ProtectionMode && Status is { } status)
        {
            var decision = ProtectionModeResolver.Resolve(settings.ProtectionMode, status, OperatingSystem.IsMacOS());
            Decision = decision;
            if (decision.OffersSuiteDefaults && !settings.SuiteDefaultsApplied)
                _services.Settings.Update(s => ProtectionDefaults.ApplySuiteDefaults(s));
            Raise();
        }
        await ApplyAsync(settings, force: false);
    }

    /// <summary>Lleva cada parte al estado que piden los ajustes; con <paramref name="force"/> las aplica todas.</summary>
    private async Task ApplyAsync(AppSettings settings, bool force)
    {
        await _apply.WaitAsync();
        try
        {
            if (_disposed)
                return;
            var previous = _applied;
            _applied = settings;

            if (force || RealTimeInputsChanged(previous, settings))
            {
                if (settings.RealTime.Enabled)
                    await RestartRealTimeAsync(settings);
                else if (RealTime.State != RealTimeState.Off)
                    await RealTime.StopAsync();
            }

            if (settings.RealTime.WatchRemovableDrives)
                _drives.Start();
            else
                _drives.Stop();

            if ((force || previous.StartWithSystem != settings.StartWithSystem) && _startup is not null && _exePath is not null)
            {
                // Una compilación de desarrollo no se registra (no queremos bin\Debug al iniciar sesión); quitarla sí.
                var enable = settings.StartWithSystem && !IsDevelopmentBuild(_exePath);
                StartupSync.Apply(_startup, enable, _exePath);
            }

            if (force || !previous.Schedules.SequenceEqual(settings.Schedules))
                await SyncSchedulesAsync(settings);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException)
        {
            System.Diagnostics.Trace.WriteLine("ProtectionService: " + ex);
        }
        finally
        {
            _apply.Release();
        }
        Raise();
    }

    private static bool RealTimeInputsChanged(AppSettings a, AppSettings b) =>
        !a.RealTime.Equals(b.RealTime)
        || a.ProtectionMode != b.ProtectionMode
        || a.AutoQuarantine != b.AutoQuarantine
        || a.MaxFileSizeMb != b.MaxFileSizeMb
        || !a.Exclusions.SequenceEqual(b.Exclusions);

    private Task RestartRealTimeAsync(AppSettings settings)
    {
        var mode = Decision?.Mode == EffectiveProtectionMode.Suite ? ProtectionModeSetting.Suite : ProtectionModeSetting.Complement;
        return RealTime.StartAsync(RealTimeConfig.FromSettings(settings, mode));
    }

    private async Task SyncSchedulesAsync(AppSettings settings)
    {
        if (_exePath is null)
            return;
        var results = await ScheduleSynchronizer.SyncAsync(settings.Schedules, _scheduler, _exePath);
        foreach (var failed in results.Where(r => !r.Succeeded))
            System.Diagnostics.Trace.WriteLine($"Programador: {failed.Operation} {failed.Id}: {failed.Error}");
    }

    internal static bool IsDevelopmentBuild(string exePath)
    {
        var normalized = exePath.Replace('\\', '/');
        return normalized.Contains("/bin/Debug/", StringComparison.OrdinalIgnoreCase)
            || normalized.Contains("/bin/Release/", StringComparison.OrdinalIgnoreCase);
    }

    // ---- Detecciones y USB ----

    private void OnRealTimeThreat(RealTimeThreatEventArgs e)
    {
        var name = Path.GetFileName(e.Path);
        var notification = e.Quarantined
            ? new AppNotification(Strings.Get("NotifyThreatBlockedTitle"), Strings.Format("NotifyThreatBlockedBody", name, e.Signature), NotificationSeverity.Threat, "page=quarantine")
            : new AppNotification(
                Strings.Get("NotifyThreatDetectedTitle"),
                e.Error is null
                    ? Strings.Format("NotifyThreatDetectedBody", name, e.Signature)
                    : Strings.Format("NotifyThreatNotIsolatedBody", name, e.Signature, e.Error),
                NotificationSeverity.Threat,
                "page=history");
        Notify(notification);
    }

    private async Task OnDriveArrivedAsync(MountedDrive drive)
    {
        var gated = false;
        try
        {
            var label = string.IsNullOrWhiteSpace(drive.Label) ? drive.RootPath : $"{drive.Label} ({drive.RootPath})";
            var (files, _) = await Task.Run(() => RemovableScanPlanner.Plan(drive.RootPath));
            if (files.Count == 0)
                return;

            await _usbGate.WaitAsync(_usbStop.Token);
            gated = true;
            // Si hay otro análisis, se espera a que termine (antes se descartaba la unidad). Solo se avisa cuando lo
            // que corre no es otra unidad USB: esa espera es corta y no hace falta molestar.
            var warned = false;
            while (_services.Scans.Current is { IsActive: true } running)
            {
                if (!warned && !ReferenceEquals(running, _usbSession))
                {
                    Notify(new AppNotification(Strings.Format("NotifyUsbTitle", label), Strings.Get("NotifyUsbBusyBody"), NotificationSeverity.Info));
                    warned = true;
                }
                try
                {
                    await running.Completion.WaitAsync(_usbStop.Token);
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    // El resultado de ese análisis no importa aquí; solo que terminó.
                }
            }
            if (!Directory.Exists(drive.RootPath))
                return; // la desconectaron mientras esperaba

            await _services.Engine.EnsureClamdAsync();
            var started = _services.Scans.TryStart(ScanRequest.Custom(files, recursive: false));
            if (started.Started)
                _usbSession = started.Session;
            if (started.Started && !_services.Settings.Current.Notifications.ThreatsOnly)
            {
                Notify(new AppNotification(
                    Strings.Format("NotifyUsbTitle", label),
                    Strings.Format("NotifyUsbBody", Format.Number(files.Count)),
                    NotificationSeverity.Info,
                    "page=scan"));
            }
        }
        catch (OperationCanceledException)
        {
            // La app se está cerrando.
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            System.Diagnostics.Trace.WriteLine($"USB {drive.RootPath}: {ex.Message}");
        }
        finally
        {
            if (gated)
                _usbGate.Release();
        }
    }

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>El tiempo real usa el mismo clamd que los análisis de la app (lo arranca si hace falta).</summary>
    private sealed class EngineScannerProvider(EngineService engine) : IFileScannerProvider
    {
        public async Task<Func<IFileScanner>> PrepareAsync(CancellationToken cancellationToken = default)
        {
            var endpoint = await engine.EnsureClamdAsync(cancellationToken)
                ?? throw new IOException(engine.StateDetail ?? Strings.Get("EngineStopped"));
            return () => new ClamdFileScanner(new ClamdClient(endpoint));
        }
    }
}
