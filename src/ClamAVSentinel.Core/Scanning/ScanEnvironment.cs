using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scanning;

/// <summary>
/// Todo lo que necesita una sesión. Lo arma la app o el escaneo programado; así ambos usan exactamente el mismo
/// núcleo (objetivos, exclusiones, historial y log).
/// </summary>
/// <param name="Settings">Ajustes en el momento de iniciar (la sesión no ve cambios posteriores).</param>
/// <param name="History">Historial donde se anotan inicio y fin.</param>
/// <param name="LogsDirectory">Carpeta de logs (categoría "scan").</param>
/// <param name="WorkDirectory">Carpeta propia para la lista temporal de clamscan.</param>
public sealed record ScanEnvironment(AppSettings Settings, HistoryStore History, string LogsDirectory, string WorkDirectory)
{
    /// <summary>clamd; null = directo al plan B.</summary>
    public IFileScannerProvider? Scanners { get; init; }

    /// <summary>Instalación localizada; si no tiene ClamdPath se usa clamscan.</summary>
    public ClamAvInstallation? Installation { get; init; }

    /// <summary>Para ejecutar clamscan en el plan B.</summary>
    public IProcessRunner? ProcessRunner { get; init; }

    /// <summary>Base de firmas propia (--database de clamscan).</summary>
    public string? DatabaseDirectory { get; init; }

    /// <summary>Necesario si <see cref="AppSettings.AutoQuarantine"/> está activo.</summary>
    public QuarantineService? Quarantine { get; init; }

    public ScanTargets Targets { get; init; } = ScanTargets.Default;

    /// <summary>Exclusiones fijas además de las del usuario (la carpeta de cuarentena, siempre).</summary>
    public IReadOnlyList<string> AlwaysExcluded { get; init; } = [];

    /// <summary>Intervalo mínimo entre eventos de progreso.</summary>
    public TimeSpan ProgressInterval { get; init; } = TimeSpan.FromMilliseconds(150);

    /// <summary>Entorno estándar a partir de las carpetas de la app.</summary>
    public static ScanEnvironment Create(AppPaths paths, AppSettings settings, HistoryStore history) =>
        new(settings, history, paths.LogsDir, Path.Combine(paths.Root, "tmp"))
        {
            DatabaseDirectory = paths.DatabaseDir,
            AlwaysExcluded = [paths.QuarantineDir],
        };
}
