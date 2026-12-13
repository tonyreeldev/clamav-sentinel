using ClamAVSentinel.Core.Exclusions;
using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.Core.Scanning;

/// <summary>
/// Recorre los objetivos de forma perezosa. Nunca sigue enlaces simbólicos ni uniones (evita bucles y salir del
/// volumen elegido), se salta carpetas excluidas enteras y no se traga los errores: los informa por callback para
/// que cuenten como "Errores" en el resumen.
/// </summary>
public sealed class FileEnumerator
{
    // FILE_ATTRIBUTE_RECALL_ON_DATA_ACCESS: archivo solo en la nube; leerlo lo descargaría.
    private const FileAttributes RecallOnDataAccess = (FileAttributes)0x00400000;

    private static readonly EnumerationOptions OneLevel = new()
    {
        RecurseSubdirectories = false,
        IgnoreInaccessible = false,
        AttributesToSkip = 0,
        ReturnSpecialDirectories = false,
    };

    private readonly ExclusionMatcher? _matcher;
    private readonly HashSet<string> _skipDirectories;
    private readonly bool _recursive;
    private readonly HashSet<string> _lightRoots;
    private readonly DateTime _lightSinceUtc;

    /// <summary>Antigüedad máxima de los archivos que se revisan en una raíz liviana.</summary>
    public static readonly TimeSpan LightMaxAge = TimeSpan.FromDays(30);

    /// <summary>Extensiones que se revisan en una raíz liviana: ejecutables, scripts, macros y comprimidos.</summary>
    public static IReadOnlySet<string> LightExtensions { get; } =
        new HashSet<string>(RealTime.RealTimeRules.ExecutableTypes.Concat(RealTime.RealTimeRules.ContainerTypes), StringComparer.OrdinalIgnoreCase);

    /// <param name="matcher">Exclusiones (null = ninguna).</param>
    /// <param name="skipDirectories">Carpetas exactas que no se abren (no afecta a las raíces).</param>
    /// <param name="recursive">false = solo el primer nivel de cada carpeta raíz.</param>
    /// <param name="lightRoots">Raíces donde solo se devuelven archivos de riesgo modificados hace menos de <see cref="LightMaxAge"/>.</param>
    /// <param name="utcNow">Inyectable para pruebas.</param>
    public FileEnumerator(ExclusionMatcher? matcher = null, IEnumerable<string>? skipDirectories = null, bool recursive = true,
        IEnumerable<string>? lightRoots = null, DateTime? utcNow = null)
    {
        _lightRoots = new HashSet<string>((lightRoots ?? []).Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))),
            OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase);
        _lightSinceUtc = (utcNow ?? DateTime.UtcNow) - LightMaxAge;
        _matcher = matcher;
        var comparer = OperatingSystem.IsLinux() ? StringComparer.Ordinal : StringComparer.OrdinalIgnoreCase;
        _skipDirectories = new HashSet<string>(
            (skipDirectories ?? []).Select(d => Path.TrimEndingDirectorySeparator(Path.GetFullPath(d))), comparer);
        _recursive = recursive;
    }

    /// <param name="onError">(ruta, mensaje) por cada carpeta o raíz que no se pudo leer.</param>
    /// <param name="onSkip">
    /// (ruta, motivo) por cada subcarpeta sin permiso de lectura (p. ej. Temp\WinSAT de Windows): se omite en vez de
    /// contar como error. Nulo = va a <paramref name="onError"/>. Una raíz sin permiso siempre es error.
    /// </param>
    public IEnumerable<ScanFileEntry> Enumerate(
        IEnumerable<string> roots, Action<string, string>? onError = null, CancellationToken cancellationToken = default,
        Action<string, string>? onSkip = null)
    {
        foreach (var rawRoot in roots)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var root = Path.GetFullPath(rawRoot);

            if (File.Exists(root))
            {
                if (_matcher?.IsExcluded(root) == true)
                {
                    continue;
                }
                var entry = TryFileEntry(new FileInfo(root), onError);
                if (entry is { } e)
                {
                    yield return e;
                }
                continue;
            }

            if (!Directory.Exists(root))
            {
                onError?.Invoke(root, Strings.Get("ScanPathNotFound"));
                continue;
            }
            if (_matcher?.IsDirectoryExcluded(root) == true)
            {
                continue;
            }

            var light = _lightRoots.Contains(Path.TrimEndingDirectorySeparator(root));
            // Pila en vez de recursión: los árboles muy profundos no desbordan.
            var pending = new Stack<string>();
            pending.Push(root);
            while (pending.Count > 0)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var dir = pending.Pop();
                var children = ReadDirectory(dir, onError, ReferenceEquals(dir, root) ? null : onSkip);
                var subdirs = new List<string>();
                foreach (var info in children)
                {
                    if (info is DirectoryInfo sub)
                    {
                        if (_recursive && ShouldDescend(sub))
                        {
                            subdirs.Add(sub.FullName);
                        }
                        continue;
                    }
                    if (info is FileInfo file && !IsLink(file) && (!light || IsLightCandidate(file))
                        && _matcher?.IsExcluded(file.FullName) != true)
                    {
                        if (TryFileEntry(file, onError) is { } e)
                        {
                            yield return e;
                        }
                    }
                }
                // Orden inverso para que la pila respete el orden alfabético del listado.
                for (var i = subdirs.Count - 1; i >= 0; i--)
                {
                    pending.Push(subdirs[i]);
                }
            }
        }
    }

    private bool IsLightCandidate(FileInfo file)
    {
        var ext = file.Extension;
        if (ext.Length < 2 || !LightExtensions.Contains(ext[1..]))
            return false;
        try
        {
            return file.LastWriteTimeUtc >= _lightSinceUtc || file.CreationTimeUtc >= _lightSinceUtc;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true; // ante la duda, se revisa
        }
    }

    private bool ShouldDescend(DirectoryInfo dir)
    {
        if (IsLink(dir))
        {
            return false;
        }
        var path = Path.TrimEndingDirectorySeparator(dir.FullName);
        return !_skipDirectories.Contains(path) && _matcher?.IsDirectoryExcluded(path) != true;
    }

    /// <summary>
    /// Enlace simbólico o unión. Las carpetas de OneDrive también son puntos de reanálisis pero sin destino de
    /// enlace: esas sí se recorren.
    /// </summary>
    private static bool IsLink(FileSystemInfo info)
    {
        try
        {
            return (info.Attributes & FileAttributes.ReparsePoint) != 0 && info.LinkTarget is not null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si no se puede leer el destino, por seguridad no se sigue.
            return true;
        }
    }

    private static List<FileSystemInfo> ReadDirectory(string dir, Action<string, string>? onError, Action<string, string>? onDenied)
    {
        // Se lee el nivel completo dentro del try (no se puede hacer yield dentro de un try/catch).
        try
        {
            return new DirectoryInfo(dir).EnumerateFileSystemInfos("*", OneLevel).ToList();
        }
        catch (UnauthorizedAccessException) when (onDenied is not null)
        {
            onDenied(dir, Strings.Get("ScanSkippedNoAccess"));
            return [];
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException or System.Security.SecurityException)
        {
            onError?.Invoke(dir, ex.Message);
            return [];
        }
    }

    private static ScanFileEntry? TryFileEntry(FileInfo file, Action<string, string>? onError)
    {
        try
        {
            var attributes = file.Attributes;
            var cloud = OperatingSystem.IsWindows()
                && ((attributes & RecallOnDataAccess) != 0 || (attributes & FileAttributes.Offline) != 0);
            return new ScanFileEntry(file.FullName, file.Length, cloud);
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            onError?.Invoke(file.FullName, ex.Message);
            return null;
        }
    }
}
