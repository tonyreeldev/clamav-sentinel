using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.RealTime;

/// <summary>Reglas de un nivel del tiempo real.</summary>
/// <param name="Level">Nivel al que pertenecen.</param>
/// <param name="Extensions">Extensiones (sin punto, en minúsculas) que se analizan; vacío = todas.</param>
/// <param name="AutoQuarantine">El nivel pide cuarentena automática (se suma al ajuste general).</param>
/// <param name="RescanOnModify">
/// Una modificación de un archivo ya analizado vuelve a analizarlo; si es false solo cuentan los archivos nuevos
/// (creados o renombrados) y las escrituras mientras siguen en cola.
/// </param>
public sealed record RealTimeLevelRules(
    RealTimeLevel Level,
    IReadOnlySet<string> Extensions,
    bool AutoQuarantine,
    bool RescanOnModify)
{
    /// <summary>true si el nivel analiza cualquier extensión (Experto).</summary>
    public bool AllExtensions => Extensions.Count == 0;
}

/// <summary>
/// Qué archivos analiza el tiempo real en cada nivel. Mismas extensiones y reglas que la v1.0.11
/// (<c>src-tauri/src/helpers/real_time.rs</c>: <c>EXECUTABLE_TYPES</c>, <c>CONTAINER_TYPES</c> y
/// <c>behavior_config</c>), más los temporales de descarga, que se ignoran hasta que se renombren.
/// </summary>
public static class RealTimeRules
{
    /// <summary>Ejecutables, scripts, instaladores y accesos directos: la primera etapa habitual de una infección.</summary>
    public static IReadOnlyList<string> ExecutableTypes { get; } =
    [
        "exe", "dll", "com", "scr", "msi", "msix", "bat", "cmd", "ps1", "js", "jse", "vbs", "vbe", "wsf", "hta", "jar", "lnk",
    ];

    /// <summary>Contenedores que suelen traerlos: Office con macros, comprimidos e imágenes de disco.</summary>
    public static IReadOnlyList<string> ContainerTypes { get; } =
        ["pdf", "docm", "xlsm", "pptm", "zip", "rar", "7z", "cab", "iso", "img"];

    /// <summary>Sufijos de descargas a medio escribir (Chrome/Edge, Firefox, Safari y genéricos).</summary>
    public static IReadOnlyList<string> DownloadTempSuffixes { get; } =
        [".crdownload", ".part", ".download", ".tmp", ".partial"];

    /// <summary>Prefijo de los archivos de bloqueo de Office ("~$Libro.xlsx").</summary>
    public const string OfficeLockPrefix = "~$";

    private static readonly RealTimeLevelRules Balanced = new(
        RealTimeLevel.Balanced, Set(ExecutableTypes, ContainerTypes), AutoQuarantine: true, RescanOnModify: false);

    private static readonly RealTimeLevelRules Safe = new(
        RealTimeLevel.Safe, Set(ExecutableTypes), AutoQuarantine: false, RescanOnModify: false);

    private static readonly RealTimeLevelRules Strict = new(
        RealTimeLevel.Strict, Set(ExecutableTypes, ContainerTypes, ["txt"]), AutoQuarantine: true, RescanOnModify: true);

    private static readonly RealTimeLevelRules Expert = new(
        RealTimeLevel.Expert, new HashSet<string>(), AutoQuarantine: false, RescanOnModify: true);

    /// <summary>Reglas del nivel; un valor desconocido usa Equilibrado.</summary>
    public static RealTimeLevelRules For(RealTimeLevel level) => level switch
    {
        RealTimeLevel.Safe => Safe,
        RealTimeLevel.Strict => Strict,
        RealTimeLevel.Expert => Expert,
        _ => Balanced,
    };

    /// <summary>
    /// true si el archivo se analiza en ese nivel: no es un temporal de descarga y su extensión está en la lista
    /// (Experto: cualquiera). Solo mira el nombre, no toca el disco.
    /// </summary>
    public static bool ShouldScan(string path, RealTimeLevel level) => ShouldScan(path, For(level));

    /// <inheritdoc cref="ShouldScan(string, RealTimeLevel)"/>
    public static bool ShouldScan(string path, RealTimeLevelRules rules)
    {
        ArgumentNullException.ThrowIfNull(rules);
        if (string.IsNullOrEmpty(path) || Path.GetFileName(path).Length == 0 || IsDownloadTemp(path))
        {
            return false;
        }
        if (rules.AllExtensions)
        {
            return true;
        }
        var ext = Path.GetExtension(path);
        return ext.Length > 1 && rules.Extensions.Contains(ext[1..]);
    }

    /// <summary>
    /// Temporal de descarga o de bloqueo de Office: se ignora; cuando el navegador lo renombre al nombre final llega
    /// un evento nuevo y entonces sí se analiza. También lo que está dentro de un paquete ".download" de Safari.
    /// </summary>
    public static bool IsDownloadTemp(string path)
    {
        if (string.IsNullOrEmpty(path))
        {
            return false;
        }
        var trimmed = Path.TrimEndingDirectorySeparator(path);
        var name = Path.GetFileName(trimmed);
        if (name.StartsWith(OfficeLockPrefix, StringComparison.Ordinal) || HasTempSuffix(name))
        {
            return true;
        }
        var parent = Path.GetFileName(Path.GetDirectoryName(trimmed) ?? string.Empty);
        return parent.EndsWith(".download", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasTempSuffix(string name)
    {
        foreach (var suffix in DownloadTempSuffixes)
        {
            if (name.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private static HashSet<string> Set(params IEnumerable<string>[] lists) =>
        new(lists.SelectMany(l => l), StringComparer.OrdinalIgnoreCase);
}
