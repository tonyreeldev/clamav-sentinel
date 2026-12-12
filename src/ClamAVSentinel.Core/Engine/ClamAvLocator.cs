namespace ClamAVSentinel.Core.Engine;

/// <summary>
/// Localiza clamscan, clamd y freshclam. Primero las carpetas conocidas (inyectadas por Platform), y solo si
/// faltan, las entradas absolutas del PATH. Nunca la carpeta actual ni entradas relativas (fallo de where/which).
/// Cada binario se busca por separado porque clamd suele estar en sbin y clamscan en bin.
/// </summary>
public sealed class ClamAvLocator : IClamAvLocator
{
    private readonly IReadOnlyList<string> _knownDirectories;
    private readonly IReadOnlyList<string> _pathDirectories;
    private readonly string _executableExtension;

    /// <param name="knownDirectories">Carpetas conocidas por SO, en orden de preferencia.</param>
    /// <param name="pathVariable">Contenido del PATH (null = no usarlo).</param>
    /// <param name="executableExtension">".exe" en Windows, "" en Unix.</param>
    /// <param name="pathSeparator">Separador del PATH; por defecto el del SO.</param>
    public ClamAvLocator(
        IEnumerable<string> knownDirectories,
        string? pathVariable,
        string executableExtension,
        char? pathSeparator = null)
    {
        _knownDirectories = knownDirectories.Where(Path.IsPathFullyQualified).ToList();
        _pathDirectories = ParsePath(pathVariable, pathSeparator ?? Path.PathSeparator);
        _executableExtension = executableExtension;
    }

    public ClamAvInstallation? Locate()
    {
        var clamscan = Find("clamscan");
        if (clamscan is null)
        {
            return null;
        }
        var clamd = Find("clamd");
        var freshclam = Find("freshclam");

        var fromPath = clamscan.Value.FromPath
            || clamd is { FromPath: true }
            || freshclam is { FromPath: true };
        return new ClamAvInstallation(
            clamscan.Value.FullPath,
            clamd?.FullPath,
            freshclam?.FullPath,
            fromPath ? ClamAvSource.Path : ClamAvSource.KnownLocation);
    }

    private (string FullPath, bool FromPath)? Find(string name)
    {
        var fileName = name + _executableExtension;
        foreach (var dir in _knownDirectories)
        {
            if (IsExecutable(Path.Combine(dir, fileName)) is { } hit)
            {
                return (hit, false);
            }
        }
        foreach (var dir in _pathDirectories)
        {
            if (IsExecutable(Path.Combine(dir, fileName)) is { } hit)
            {
                return (hit, true);
            }
        }
        return null;
    }

    internal static IReadOnlyList<string> ParsePath(string? pathVariable, char separator)
    {
        if (string.IsNullOrWhiteSpace(pathVariable))
        {
            return [];
        }
        return pathVariable
            .Split(separator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(p => p.Trim('"'))
            // Solo absolutas: "." o "bin" harían depender el resultado de la carpeta actual.
            .Where(Path.IsPathFullyQualified)
            .ToList();
    }

    private static string? IsExecutable(string candidate)
    {
        try
        {
            if (!File.Exists(candidate))
            {
                return null;
            }
            if (!OperatingSystem.IsWindows())
            {
                const UnixFileMode anyExecute = UnixFileMode.UserExecute | UnixFileMode.GroupExecute | UnixFileMode.OtherExecute;
                if ((File.GetUnixFileMode(candidate) & anyExecute) == 0)
                {
                    return null;
                }
            }
            return Path.GetFullPath(candidate);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }
}
