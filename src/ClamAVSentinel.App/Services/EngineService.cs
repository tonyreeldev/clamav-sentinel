using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Engine.Signatures;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Logging;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Platform;

namespace ClamAVSentinel.App.Services;

public enum EngineState { Missing, Stopped, Starting, Running, Error }

/// <summary>
/// ClamAV para la interfaz: dónde está, si clamd responde, qué firmas hay y cómo actualizarlas.
/// El estado que se muestra es siempre el real (si clamd no arrancó, se dice y por qué).
/// </summary>
public sealed class EngineService : IAsyncDisposable
{
    private readonly AppPaths _paths;
    private readonly SettingsStore _settings;
    private readonly HistoryStore _history;
    private readonly IProcessRunner _runner = new ProcessRunner();
    private FreshclamUpdater? _updater;
    private AppSettings _applied;
    // Crear y arrancar clamd de a uno: el tiempo real, la USB, el programado y la interfaz llegan a la vez.
    private readonly SemaphoreSlim _ensureGate = new(1, 1);
    private bool _restartPending;

    /// <summary>
    /// Hay un análisis en curso: un cambio de opciones del motor espera a que termine (si no, se apagaría clamd
    /// debajo del análisis y lo que falta saldría como error). Lo conecta <see cref="AppServices"/>.
    /// </summary>
    public Func<bool>? IsScanActive { get; set; }

    /// <summary>Límite de clamd (MaxFileSize/MaxScanSize): los ajustes aceptan más, pero clamd no pasa de 4000 MB.</summary>
    internal const int ClamdMaxLimitMb = 4000;

    public EngineService(AppPaths paths, SettingsStore settings, HistoryStore history)
    {
        _paths = paths;
        _settings = settings;
        _history = history;
        _applied = settings.Current;
        settings.Changed += (_, s) => _ = OnSettingsChangedAsync(s);
        Refresh();
    }

    public event EventHandler? Changed;

    public ClamAvInstallation? Installation { get; private set; }
    public ClamdManager? Clamd { get; private set; }
    public EngineState State { get; private set; } = EngineState.Missing;
    public string? StateDetail { get; private set; }
    public string? ClamdVersion { get; private set; }

    /// <summary>Dónde escucha el clamd propio ("127.0.0.1:49623" o la ruta del socket); null si no está corriendo.</summary>
    public string? EndpointText => Clamd?.CurrentEndpoint switch
    {
        Core.Engine.Clamd.TcpClamdEndpoint tcp => "127.0.0.1:" + tcp.Port,
        Core.Engine.Clamd.UnixSocketClamdEndpoint unix => unix.Path,
        _ => null,
    };

    /// <summary>
    /// Solo el número de versión de lo que responde clamd ("ClamAV 1.5.5/28209/Sat Dec 12 01:27:00 2026" → "1.5.5"):
    /// la cadena entera no entra en la barra lateral (queda en la descripción emergente).
    /// </summary>
    public static string ShortVersion(string? clamdVersion)
    {
        if (string.IsNullOrWhiteSpace(clamdVersion))
            return "";
        var first = clamdVersion.Split('/', 2)[0].Trim();
        return first.StartsWith("ClamAV ", StringComparison.OrdinalIgnoreCase) ? first["ClamAV ".Length..].Trim() : first;
    }
    public SignatureInfo Signatures { get; private set; } = new([]);
    public bool IsUpdating => _updater?.IsRunning ?? false;
    public IProcessRunner Runner => _runner;
    public AppPaths Paths => _paths;

    /// <summary>Vuelve a buscar ClamAV (p. ej. después de instalarlo) y relee las firmas.</summary>
    public void Refresh()
    {
        Installation = PlatformDefaults.CreateClamAvLocator().Locate();
        Signatures = SignatureInfo.Read(_paths.DatabaseDir);
        if (Installation is null)
        {
            State = EngineState.Missing;
            StateDetail = null;
        }
        else if (State == EngineState.Missing)
        {
            State = EngineState.Stopped;
        }
        Raise();
    }

    /// <summary>Arranca (o reutiliza, si es de confianza) el clamd propio. Devuelve el endpoint o null con el motivo en StateDetail.</summary>
    public async Task<ClamdEndpoint?> EnsureClamdAsync(CancellationToken ct = default)
    {
        await _ensureGate.WaitAsync(ct);
        try
        {
            return await EnsureClamdCoreAsync(ct);
        }
        finally
        {
            _ensureGate.Release();
        }
    }

    private async Task<ClamdEndpoint?> EnsureClamdCoreAsync(CancellationToken ct)
    {
        if (Installation?.ClamdPath is not { } clamdPath)
        {
            State = Installation is null ? EngineState.Missing : EngineState.Error;
            StateDetail = Installation is null ? null : "clamd no está instalado junto a clamscan";
            Raise();
            return null;
        }
        if (!Signatures.HasSignatures)
        {
            State = EngineState.Stopped;
            StateDetail = "Sin firmas: primero hay que descargarlas";
            Raise();
            return null;
        }
        Clamd ??= CreateManager(clamdPath);
        State = EngineState.Starting;
        StateDetail = null;
        Raise();
        try
        {
            var endpoint = await Clamd.EnsureRunningAsync(ct);
            ClamdVersion = await TryVersionAsync(endpoint, ct);
            State = EngineState.Running;
            Raise();
            return endpoint;
        }
        catch (ClamdStartException ex)
        {
            State = EngineState.Error;
            StateDetail = ex.LastOutput.Count > 0 ? $"{ex.Message}: {ex.LastOutput[^1]}" : ex.Message;
            Raise();
            return null;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or UnauthorizedAccessException)
        {
            State = EngineState.Error;
            StateDetail = ex.Message;
            Raise();
            return null;
        }
    }

    private ClamdManager CreateManager(string clamdPath)
    {
        var s = _settings.Current;
        var options = new ClamdManagerOptions(clamdPath, _paths.ClamAvDir, _paths.DatabaseDir,
            Math.Min(s.MaxFileSizeMb, ClamdMaxLimitMb) * 1024L * 1024L, Math.Min(s.MaxScanSizeMb, ClamdMaxLimitMb) * 1024L * 1024L)
        {
            UseUnixSocket = PlatformDefaults.ClamdUsesUnixSocket,
            MaxConnections = s.ScanConnections,
            MaxThreads = Math.Max(8, s.ScanConnections * 2),
            ScanArchive = s.ScanArchives,
            DetectPua = s.DetectPua,
            HeuristicAlerts = s.HeuristicAlerts,
        };
        return new ClamdManager(options, _runner, PlatformDefaults.CreateClamdOwnershipVerifier());
    }

    /// <summary>clamd lee estas opciones solo al arrancar: si cambian, se apaga y el próximo análisis lo arranca de nuevo.</summary>
    private async Task OnSettingsChangedAsync(AppSettings s)
    {
        var old = _applied;
        _applied = s;
        if (Clamd is null || (old.ScanArchives == s.ScanArchives && old.DetectPua == s.DetectPua && old.HeuristicAlerts == s.HeuristicAlerts
            && old.MaxFileSizeMb == s.MaxFileSizeMb && old.MaxScanSizeMb == s.MaxScanSizeMb && old.ScanConnections == s.ScanConnections))
            return;
        if (IsScanActive?.Invoke() == true)
        {
            _restartPending = true; // se aplica al terminar el análisis (ApplyPendingRestartAsync)
            return;
        }
        await RestartClamdAsync();
    }

    /// <summary>Si un cambio de opciones quedó esperando a que terminara un análisis, apaga clamd ahora.</summary>
    public async Task ApplyPendingRestartAsync()
    {
        if (!_restartPending || IsScanActive?.Invoke() == true)
            return;
        _restartPending = false;
        await RestartClamdAsync();
    }

    private async Task RestartClamdAsync()
    {
        await _ensureGate.WaitAsync();
        try
        {
            if (Clamd is not { } clamd)
                return;
            Clamd = null;
            await clamd.DisposeAsync();
            State = EngineState.Stopped;
        }
        finally
        {
            _ensureGate.Release();
        }
        Raise();
    }

    /// <summary>Entorno de un análisis: clamd si está corriendo; si no, la sesión usa clamscan.</summary>
    public ScanEnvironment CreateScanEnvironment(QuarantineService quarantine) =>
        ScanEnvironment.Create(_paths, _settings.Current, _history) with
        {
            Scanners = State == EngineState.Running && Clamd is not null ? new ClamdFileScannerProvider(Clamd) : null,
            Installation = Installation,
            ProcessRunner = _runner,
            Quarantine = quarantine,
        };

    private static async Task<string?> TryVersionAsync(ClamdEndpoint endpoint, CancellationToken ct)
    {
        try
        {
            return await new ClamdClient(endpoint).VersionAsync(ct);
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or System.Net.Sockets.SocketException)
        {
            return null;
        }
    }

    /// <summary>Descarga/actualiza las firmas con freshclam y deja el resultado en el historial con su log.</summary>
    public async Task<UpdateResult?> UpdateSignaturesAsync(Action<string>? onLine = null, CancellationToken ct = default)
    {
        if (Installation?.FreshclamPath is not { } freshclam)
            return null;
        _updater ??= new FreshclamUpdater(_runner, freshclam, _paths.DatabaseDir, Path.Combine(_paths.ClamAvDir, "freshclam.conf"));
        using var log = OperationLog.Create(_paths.LogsDir, "update");
        void Line(string l)
        {
            // La barra de progreso de freshclam ("Time: … ETA …") son cientos de líneas: ni al log ni a la pantalla.
            if (IsProgressLine(l))
                return;
            log.Write(l);
            onLine?.Invoke(l);
        }
        _updater.OutputLine += Line;
        Raise();
        UpdateResult result;
        try
        {
            result = await _updater.UpdateAsync(ct);
        }
        finally
        {
            _updater.OutputLine -= Line;
        }
        var failed = result as UpdateResult.Failed;
        _history.Append(new HistoryEntry
        {
            Kind = failed is null ? HistoryKind.SignatureUpdate : HistoryKind.SignatureUpdateFailed,
            Status = failed is null ? HistoryStatus.Success : HistoryStatus.Error,
            LogId = log.Id,
            Details = failed is null ? [] : new() { [HistoryDetailKeys.ErrorMessage] = failed.Reason },
        });
        Signatures = SignatureInfo.Read(_paths.DatabaseDir);
        // clamd revisa las firmas cada 10 min (SelfCheck); RELOAD las aplica ya, sin cortar el tiempo real.
        if (result is UpdateResult.Updated && Clamd?.CurrentEndpoint is { } endpoint)
        {
            await new ClamdClient(endpoint).ReloadAsync(ct);
            ClamdVersion = await TryVersionAsync(endpoint, ct) ?? ClamdVersion;
        }
        Raise();
        return result;
    }

    internal static bool IsProgressLine(string line) =>
        line.TrimStart().StartsWith("Time:", StringComparison.Ordinal) && line.Contains("ETA", StringComparison.Ordinal);

    private void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    public async ValueTask DisposeAsync()
    {
        if (Clamd is not null)
            await Clamd.DisposeAsync();
    }

    /// <summary>
    /// Suelta clamd sin apagarlo: el modo programado sin ventana lo usa cuando la app está abierta, porque ese clamd
    /// (registrado en clamd.instance.json) puede ser el que usa la app; ella lo apaga al salir.
    /// </summary>
    public void Detach() => Clamd = null;
}
