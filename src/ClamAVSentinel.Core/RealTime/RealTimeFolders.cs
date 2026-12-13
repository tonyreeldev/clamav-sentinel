using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.RealTime;

/// <summary>Carpetas a vigilar ya comprobadas: las que existen (sin duplicados ni anidadas) y las que faltan.</summary>
public sealed record RealTimeFolderPlan(IReadOnlyList<string> Existing, IReadOnlyList<string> Missing);

/// <summary>
/// Carpetas del tiempo real según el modo efectivo (spec 5.0): complemento → Descargas y Escritorio; suite → además
/// Documentos y la carpeta temporal del usuario. Siempre se suman las carpetas extra del usuario.
/// </summary>
public static class RealTimeFolders
{
    /// <summary>
    /// Carpetas propias del modo en el SO actual. <paramref name="effectiveMode"/> debe estar ya resuelto; si llega
    /// <see cref="ProtectionModeSetting.Auto"/> se usa complemento (lo más prudente: menos carpetas).
    /// </summary>
    public static IReadOnlyList<string> DefaultFolders(ProtectionModeSetting effectiveMode)
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>
        {
            string.IsNullOrEmpty(home) ? string.Empty : Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
        };
        if (effectiveMode == ProtectionModeSetting.Suite)
        {
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments));
            list.Add(Path.GetTempPath());
        }
        // Adjuntos de Outlook clásico (en los dos modos): solo si existe, para no avisar de una carpeta que falta a
        // quien no usa Outlook.
        if (OutlookAttachmentFolder(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), OperatingSystem.IsWindows()) is { } outlook
            && Directory.Exists(outlook))
        {
            list.Add(outlook);
        }
        return list.Where(p => !string.IsNullOrWhiteSpace(p)).ToList();
    }

    /// <summary>
    /// Carpeta donde Outlook clásico guarda cada adjunto al abrirlo o previsualizarlo (su OutlookSecureTempFolder, con
    /// un nombre al azar, vive dentro): vigilarla revisa el adjunto antes de que se ejecute. El Outlook nuevo guarda en
    /// Descargas, que ya se vigila. Null fuera de Windows o sin carpeta local.
    /// </summary>
    public static string? OutlookAttachmentFolder(string? localAppData, bool isWindows) =>
        isWindows && !string.IsNullOrEmpty(localAppData)
            ? Path.Combine(localAppData, "Microsoft", "Windows", "INetCache", "Content.Outlook")
            : null;

    /// <summary>
    /// Carpetas del modo + extra del usuario, normalizadas, sin duplicados ni anidadas. No comprueba si existen
    /// (eso lo hace <see cref="Resolve"/> al activar, para que una carpeta creada después cuente al reintentar).
    /// </summary>
    /// <param name="defaults">Inyectable para pruebas; por defecto <see cref="DefaultFolders"/>.</param>
    /// <param name="ignoreCase">null = según el SO (Windows y macOS no distinguen mayúsculas).</param>
    public static IReadOnlyList<string> For(
        ProtectionModeSetting effectiveMode,
        IEnumerable<string>? extraFolders = null,
        Func<ProtectionModeSetting, IEnumerable<string>>? defaults = null,
        bool? ignoreCase = null)
    {
        var all = (defaults ?? DefaultFolders)(effectiveMode).Concat(extraFolders ?? []);
        return ScanTargets.KeepOutermost(NormalizeAll(all), Comparison(ignoreCase));
    }

    /// <summary>Separa las carpetas que existen (más externas, sin duplicados) de las que no.</summary>
    /// <param name="directoryExists">Inyectable para pruebas.</param>
    public static RealTimeFolderPlan Resolve(
        IEnumerable<string> folders, Func<string, bool>? directoryExists = null, bool? ignoreCase = null)
    {
        ArgumentNullException.ThrowIfNull(folders);
        var exists = directoryExists ?? Directory.Exists;
        var comparison = Comparison(ignoreCase);
        var normalized = NormalizeAll(folders).Distinct(StringComparer.FromComparison(comparison)).ToList();
        var existing = ScanTargets.KeepOutermost(normalized.Where(exists), comparison);
        var missing = normalized.Where(p => !exists(p)).ToList();
        return new RealTimeFolderPlan(existing, missing);
    }

    private static IEnumerable<string> NormalizeAll(IEnumerable<string> paths)
    {
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
            {
                continue;
            }
            string normalized;
            try
            {
                normalized = ScanTargets.Normalize(path);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                // Ruta mal formada en los ajustes: se descarta en vez de tumbar la activación.
                continue;
            }
            yield return normalized;
        }
    }

    private static StringComparison Comparison(bool? ignoreCase) =>
        (ignoreCase ?? (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
}
