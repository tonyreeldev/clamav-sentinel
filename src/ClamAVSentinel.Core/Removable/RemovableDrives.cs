namespace ClamAVSentinel.Core.Removable;

/// <summary>Una unidad montada, tal como la ve el sondeo.</summary>
/// <param name="RootPath">Raíz ("E:\" o "/Volumes/USB").</param>
/// <param name="IsRemovable">Extraíble según el SO (en macOS: cualquier volumen de /Volumes que no sea el del sistema).</param>
/// <param name="IsNetwork">Unidad de red: nunca se analiza al conectarse.</param>
/// <param name="IsOptical">CD/DVD: fuera.</param>
public sealed record MountedDrive(string RootPath, string Label, bool IsRemovable, bool IsNetwork, bool IsOptical, long TotalBytes);

/// <summary>Fuente de unidades montadas (el SO real o una lista falsa en las pruebas).</summary>
public interface IMountedDriveSource
{
    IReadOnlyList<MountedDrive> GetDrives();
}

/// <summary>
/// Unidades que se analizan al conectarse: extraíbles, locales y no ópticas; nunca el volumen del sistema ni los
/// que la app ignora (p. ej. una imagen .dmg montada por un instalador).
/// </summary>
public static class RemovableDriveFilter
{
    public static bool ShouldScan(MountedDrive drive, IReadOnlyCollection<string>? ignoredRoots = null)
    {
        ArgumentNullException.ThrowIfNull(drive);
        if (!drive.IsRemovable || drive.IsNetwork || drive.IsOptical)
            return false;
        var root = Normalize(drive.RootPath);
        if (root is "/" or "/System/Volumes/Data")
            return false;
        var system = Normalize(Path.GetPathRoot(Environment.SystemDirectory) ?? "");
        if (system.Length > 0 && string.Equals(root, system, StringComparison.OrdinalIgnoreCase))
            return false;
        return ignoredRoots is null || !ignoredRoots.Any(r => string.Equals(Normalize(r), root, Comparison));
    }

    /// <summary>Unidades nuevas entre dos sondeos (por raíz).</summary>
    public static IReadOnlyList<MountedDrive> Arrived(IEnumerable<MountedDrive> before, IEnumerable<MountedDrive> now)
    {
        var known = before.Select(d => Normalize(d.RootPath)).ToHashSet(StringComparer.FromComparison(Comparison));
        return now.Where(d => !known.Contains(Normalize(d.RootPath))).ToList();
    }

    private static StringComparison Comparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    private static string Normalize(string path)
    {
        var p = path.Replace('\\', Path.DirectorySeparatorChar);
        return p.Length > 1 && !p.EndsWith(":" + Path.DirectorySeparatorChar, StringComparison.Ordinal)
            ? p.TrimEnd(Path.DirectorySeparatorChar)
            : p;
    }
}

/// <summary>
/// Vigila la conexión de unidades extraíbles por sondeo (cada 2 s por defecto): funciona igual en Windows y macOS
/// sin eventos WMI ni notificaciones de IOKit, y cada montaje se avisa una sola vez.
/// </summary>
public sealed class RemovableDriveWatcher : IDisposable
{
    private readonly IMountedDriveSource _source;
    private readonly TimeProvider _time;
    private readonly TimeSpan _interval;
    private readonly Lock _gate = new();
    private IReadOnlyList<MountedDrive> _last = [];
    private ITimer? _timer;

    public RemovableDriveWatcher(IMountedDriveSource source, TimeSpan? interval = null, TimeProvider? time = null)
    {
        _source = source;
        _interval = interval ?? TimeSpan.FromSeconds(2);
        _time = time ?? TimeProvider.System;
    }

    /// <summary>Raíces que no se analizan (las agrega la app, p. ej. imágenes propias).</summary>
    public HashSet<string> IgnoredRoots { get; } = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Unidad extraíble recién conectada (no se avisa de las que ya estaban al empezar).</summary>
    public event EventHandler<MountedDrive>? DriveArrived;

    public bool IsRunning => _timer is not null;

    public void Start()
    {
        lock (_gate)
        {
            if (_timer is not null)
                return;
            _last = SafeGet();
            _timer = _time.CreateTimer(_ => Poll(), null, _interval, _interval);
        }
    }

    public void Stop()
    {
        lock (_gate)
        {
            _timer?.Dispose();
            _timer = null;
        }
    }

    /// <summary>Un sondeo (lo llama el temporizador; público para las pruebas).</summary>
    public void Poll()
    {
        IReadOnlyList<MountedDrive> arrived;
        lock (_gate)
        {
            var now = SafeGet();
            arrived = RemovableDriveFilter.Arrived(_last, now);
            _last = now;
        }
        foreach (var drive in arrived)
        {
            if (RemovableDriveFilter.ShouldScan(drive, IgnoredRoots))
                DriveArrived?.Invoke(this, drive);
        }
    }

    private IReadOnlyList<MountedDrive> SafeGet()
    {
        try
        {
            return _source.GetDrives();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return _last;
        }
    }

    public void Dispose() => Stop();
}

/// <summary>Unidades del SO con <see cref="DriveInfo"/>.</summary>
public sealed class SystemMountedDriveSource : IMountedDriveSource
{
    public IReadOnlyList<MountedDrive> GetDrives()
    {
        var list = new List<MountedDrive>();
        foreach (var d in DriveInfo.GetDrives())
        {
            bool ready;
            try
            {
                ready = d.IsReady;
            }
            catch (IOException)
            {
                ready = false;
            }
            if (!ready)
                continue;

            var root = d.RootDirectory.FullName;
            var removable = OperatingSystem.IsMacOS()
                ? root.StartsWith("/Volumes/", StringComparison.Ordinal) && d.DriveType != DriveType.Network
                : d.DriveType == DriveType.Removable;
            long total;
            string label;
            try
            {
                total = d.TotalSize;
                label = d.VolumeLabel;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                total = 0;
                label = "";
            }
            list.Add(new MountedDrive(root, label, removable, d.DriveType == DriveType.Network, d.DriveType == DriveType.CDRom, total));
        }
        return list;
    }
}

/// <summary>
/// Qué se analiza al conectar una unidad (nivel Equilibrado): todo el primer nivel y, en el resto, solo ejecutables,
/// scripts, comprimidos y documentos con macros. Con tope para no eternizar un disco grande ("Analizar todo" aparte).
/// </summary>
public static class RemovableScanPlanner
{
    public const int DefaultMaxFiles = 5000;

    public static readonly IReadOnlySet<string> RiskyExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        // Ejecutables y bibliotecas
        ".exe", ".dll", ".scr", ".com", ".pif", ".cpl", ".sys", ".msi", ".msp", ".app", ".dylib", ".so", ".elf", ".bin", ".pkg", ".dmg",
        // Scripts y accesos directos
        ".bat", ".cmd", ".ps1", ".psm1", ".vbs", ".vbe", ".js", ".jse", ".wsf", ".wsh", ".hta", ".lnk", ".url", ".inf", ".reg", ".sh", ".command", ".py", ".jar",
        // Comprimidos e imágenes de disco
        ".zip", ".rar", ".7z", ".cab", ".iso", ".img", ".gz", ".tgz", ".bz2", ".xz", ".tar", ".arj", ".lzh",
        // Documentos con macros o contenido activo
        ".doc", ".docm", ".dot", ".dotm", ".xls", ".xlsm", ".xlsb", ".xlt", ".xltm", ".xlam", ".ppt", ".pptm", ".potm", ".ppam", ".rtf", ".pdf", ".one", ".chm",
    };

    /// <summary>Archivos a analizar y si se cortó por el tope.</summary>
    public static (IReadOnlyList<string> Files, bool Truncated) Plan(string root, int maxFiles = DefaultMaxFiles)
    {
        var files = new List<string>();
        var options = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint };
        try
        {
            foreach (var f in Directory.EnumerateFiles(root, "*", options))
            {
                if (files.Count >= maxFiles)
                    return (files, true);
                files.Add(f);
            }
            var deep = new EnumerationOptions { IgnoreInaccessible = true, AttributesToSkip = FileAttributes.ReparsePoint, RecurseSubdirectories = true };
            foreach (var dir in Directory.EnumerateDirectories(root, "*", options))
            {
                foreach (var f in Directory.EnumerateFiles(dir, "*", deep))
                {
                    if (!RiskyExtensions.Contains(Path.GetExtension(f)))
                        continue;
                    if (files.Count >= maxFiles)
                        return (files, true);
                    files.Add(f);
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Unidad retirada a mitad: se analiza lo que se alcanzó a listar.
        }
        return (files, false);
    }
}
