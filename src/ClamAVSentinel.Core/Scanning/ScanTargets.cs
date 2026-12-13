namespace ClamAVSentinel.Core.Scanning;

/// <summary>Objetivos resueltos: raíces a recorrer y carpetas exactas que el recorrido no debe abrir.</summary>
/// <param name="SkipDirectories">
/// Rutas exactas (no prefijos) que se saltan al bajar: p. ej. /Volumes en macOS, cuyos volúmenes locales ya van como
/// raíces propias y así no se entra en los de red.
/// </param>
/// <param name="LightRoots">
/// Raíces en las que solo se revisan archivos de riesgo recientes (Temp en el análisis rápido: miles de archivos de
/// paso que hacían durar el rápido más de 15 minutos).
/// </param>
public sealed record ResolvedTargets(IReadOnlyList<string> Roots, IReadOnlyList<string> SkipDirectories, IReadOnlyList<string>? LightRoots = null);

/// <summary>
/// Decide qué se analiza en cada tipo. La app y el escaneo programado usan la MISMA instancia y función
/// (la versión anterior analizaba carpetas distintas en cada caso).
/// </summary>
public sealed class ScanTargets
{
    private readonly Func<IEnumerable<string>> _quickCandidates;
    private readonly Func<IEnumerable<string>> _fullRoots;
    private readonly Func<IEnumerable<string>> _fullSkipDirectories;
    private readonly Func<IEnumerable<string>> _quickLight;
    private readonly Func<string, bool> _directoryExists;
    private readonly StringComparison _comparison;

    /// <param name="quickCandidates">Carpetas candidatas del análisis rápido (se filtran las que no existen).</param>
    /// <param name="fullRoots">Raíces del análisis completo.</param>
    /// <param name="fullSkipDirectories">Carpetas exactas a no abrir en el análisis completo.</param>
    /// <param name="directoryExists">Inyectable para pruebas.</param>
    /// <param name="ignoreCase">null = según el SO (Windows y macOS no distinguen mayúsculas).</param>
    public ScanTargets(
        Func<IEnumerable<string>> quickCandidates,
        Func<IEnumerable<string>> fullRoots,
        Func<IEnumerable<string>>? fullSkipDirectories = null,
        Func<string, bool>? directoryExists = null,
        bool? ignoreCase = null,
        Func<IEnumerable<string>>? quickLight = null)
    {
        _quickLight = quickLight ?? (static () => []);
        _quickCandidates = quickCandidates;
        _fullRoots = fullRoots;
        _fullSkipDirectories = fullSkipDirectories ?? (static () => []);
        _directoryExists = directoryExists ?? Directory.Exists;
        _comparison = (ignoreCase ?? (OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()))
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
    }

    /// <summary>Fuentes reales del sistema operativo actual.</summary>
    public static ScanTargets Default { get; } = new(DefaultQuickCandidates, DefaultFullRoots, DefaultFullSkipDirectories,
        quickLight: DefaultQuickLightCandidates);

    public ResolvedTargets Resolve(ScanRequest request) => request.Type switch
    {
        ScanType.Quick => QuickResolved(),
        ScanType.Full => new ResolvedTargets(Full(), _fullSkipDirectories().ToList()),
        _ => new ResolvedTargets(Custom(request.Paths), []),
    };

    /// <summary>Carpetas del análisis rápido: existentes, sin duplicados y solo las más externas.</summary>
    public IReadOnlyList<string> Quick() =>
        KeepOutermost(_quickCandidates().Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize).Where(_directoryExists), _comparison);

    private ResolvedTargets QuickResolved()
    {
        var roots = Quick();
        var light = _quickLight().Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize).ToList();
        return new ResolvedTargets(roots, [], roots.Where(r => light.Any(l => string.Equals(l, r, _comparison))).ToList());
    }

    /// <summary>Carpetas temporales del análisis rápido: solo archivos de riesgo recientes.</summary>
    public static IEnumerable<string> DefaultQuickLightCandidates()
    {
        if (!OperatingSystem.IsWindows())
            return [];
        var list = new List<string> { Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath() };
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (!string.IsNullOrEmpty(local))
            list.Add(Path.Combine(local, "Temp"));
        return list;
    }

    /// <summary>Raíces del análisis completo (solo duplicados exactos: "/" y /Volumes/X conviven a propósito).</summary>
    public IReadOnlyList<string> Full() =>
        _fullRoots().Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize)
            .Distinct(StringComparer.FromComparison(_comparison)).ToList();

    /// <summary>Rutas elegidas tal cual (archivos o carpetas); las inexistentes se informan como error al recorrer.</summary>
    public IReadOnlyList<string> Custom(IEnumerable<string> paths) =>
        KeepOutermost(paths.Where(p => !string.IsNullOrWhiteSpace(p)).Select(Normalize), _comparison);

    /// <summary>Quita duplicados y rutas contenidas en otra de la lista (con límite de carpeta).</summary>
    public static IReadOnlyList<string> KeepOutermost(IEnumerable<string> paths, StringComparison comparison)
    {
        var result = new List<string>();
        // Las más cortas primero: un padre siempre se procesa antes que sus hijos.
        foreach (var path in paths.Distinct(StringComparer.FromComparison(comparison)).OrderBy(p => p.Length))
        {
            if (!result.Any(parent => IsSameOrInside(path, parent, comparison)))
            {
                result.Add(path);
            }
        }
        return result;
    }

    internal static bool IsSameOrInside(string path, string parent, StringComparison comparison)
    {
        if (string.Equals(path, parent, comparison))
        {
            return true;
        }
        var prefix = Path.EndsInDirectorySeparator(parent) ? parent : parent + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, comparison);
    }

    internal static string Normalize(string path)
    {
        var full = Path.GetFullPath(path);
        // "C:\" y "/" conservan el separador; el resto se queda sin él.
        return full.Length > Path.GetPathRoot(full)!.Length ? Path.TrimEndingDirectorySeparator(full) : full;
    }

    /// <summary>Candidatas del análisis rápido en el SO actual.</summary>
    public static IEnumerable<string> DefaultQuickCandidates()
    {
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        var list = new List<string>
        {
            Environment.GetFolderPath(Environment.SpecialFolder.DesktopDirectory),
            Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments),
            Path.Combine(home, "Downloads"),
            Environment.GetFolderPath(Environment.SpecialFolder.MyPictures),
            Environment.GetFolderPath(Environment.SpecialFolder.MyVideos),
            Environment.GetFolderPath(Environment.SpecialFolder.MyMusic),
        };

        if (OperatingSystem.IsWindows())
        {
            list.Add(Environment.GetEnvironmentVariable("TEMP") ?? Path.GetTempPath());
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            if (!string.IsNullOrEmpty(local))
            {
                list.Add(Path.Combine(local, "Temp"));
            }
            list.Add(Environment.GetFolderPath(Environment.SpecialFolder.Startup));
        }
        else if (OperatingSystem.IsMacOS())
        {
            // .NET no conoce "Movies" en macOS como MyVideos en todas las versiones.
            list.Add(Path.Combine(home, "Movies"));
            list.Add(Path.Combine(home, "Library", "LaunchAgents"));
            list.Add("/Applications");
        }
        else
        {
            list.Add(Path.Combine(home, ".config", "autostart"));
        }

        return list.Where(p => !string.IsNullOrEmpty(p));
    }

    /// <summary>Raíces del análisis completo en el SO actual.</summary>
    public static IEnumerable<string> DefaultFullRoots()
    {
        if (OperatingSystem.IsWindows())
        {
            return SafeDrives()
                .Where(d => d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.RootDirectory.FullName)
                .ToList();
        }

        var roots = new List<string> { "/" };
        if (OperatingSystem.IsMacOS())
        {
            // Volúmenes montados bajo /Volumes: solo los locales fijos (de red y extraíbles fuera cuando se detecta).
            roots.AddRange(SafeDrives()
                .Where(d => d.Name.StartsWith("/Volumes/", StringComparison.Ordinal)
                    && d.DriveType == DriveType.Fixed && d.IsReady)
                .Select(d => d.Name));
        }
        return roots;
    }

    /// <summary>Carpetas que el análisis completo no abre (pseudo sistemas de archivos y montajes duplicados).</summary>
    public static IEnumerable<string> DefaultFullSkipDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            return [];
        }
        if (OperatingSystem.IsMacOS())
        {
            // /System/Volumes/Data ya se recorre por los firmlinks de "/"; /Volumes se cubre con raíces propias.
            return ["/Volumes", "/System/Volumes", "/dev", "/private/var/vm"];
        }
        return ["/proc", "/sys", "/dev", "/run", "/mnt", "/media"];
    }

    private static DriveInfo[] SafeDrives()
    {
        try
        {
            return DriveInfo.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }
}
