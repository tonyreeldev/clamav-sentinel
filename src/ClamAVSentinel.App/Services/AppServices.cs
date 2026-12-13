using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.App.Services;

/// <summary>Raíz de composición: una instancia de cada servicio del núcleo para toda la app.</summary>
public sealed class AppServices
{
    public AppServices(AppPaths paths)
    {
        Paths = paths;
        paths.EnsureCreated();
        Settings = new SettingsStore(paths);
        // Sin esto la app arrancaba con los valores por defecto y, al guardar, pisaba el archivo; y el modo
        // programado no encontraba su análisis y borraba la tarea del SO como huérfana.
        Settings.Load();
        History = new HistoryStore(paths.HistoryDir);
        Quarantine = new QuarantineService(new QuarantineStore(paths.QuarantineDir), History);
        Engine = new EngineService(paths, Settings, History);
        Scans = new ScanCoordinator(() => Engine.CreateScanEnvironment(Quarantine));
        Engine.IsScanActive = () => Scans.IsBusy;
        Scans.Finished += (_, _) => _ = Engine.ApplyPendingRestartAsync();
    }

    public AppPaths Paths { get; }
    public SettingsStore Settings { get; }
    public HistoryStore History { get; }
    public QuarantineService Quarantine { get; }
    public EngineService Engine { get; }
    public ScanCoordinator Scans { get; }

    public static AppServices ForCurrentUser() => new(AppPaths.ForCurrentUser());
}
