using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// Confía en el clamd registrado solo si el PID está vivo, su ejecutable (proc_pidpath) es nuestro clamd y el socket
/// está en nuestra carpeta privada con permisos 600. Sin probar todavía en macOS real (etapa 1, lunes).
/// </summary>
[SupportedOSPlatform("macos")]
public sealed partial class MacClamdOwnershipVerifier : IClamdOwnershipVerifier
{
    private const int ProcPidPathInfoMaxSize = 4096;

    public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory)
    {
        if (instance.Endpoint is not UnixSocketClamdEndpoint unix)
        {
            return false;
        }
        var image = GetProcessImagePath(instance.Pid);
        if (image is null || !string.Equals(image, ResolveFinal(expectedClamdPath), StringComparison.Ordinal))
        {
            return false;
        }

        var socketDir = Path.GetDirectoryName(Path.GetFullPath(unix.Path));
        if (!string.Equals(socketDir, Path.GetFullPath(privateDirectory).TrimEnd('/'), StringComparison.Ordinal))
        {
            return false;
        }
        try
        {
            const UnixFileMode only600 = UnixFileMode.UserRead | UnixFileMode.UserWrite;
            var info = new FileInfo(unix.Path);
            return info.Exists && File.GetUnixFileMode(unix.Path) == only600;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    /// <summary>Ruta real del ejecutable del proceso, o null si no existe.</summary>
    internal static unsafe string? GetProcessImagePath(int pid)
    {
        var buffer = stackalloc byte[ProcPidPathInfoMaxSize];
        var len = proc_pidpath(pid, buffer, ProcPidPathInfoMaxSize);
        return len <= 0 ? null : Encoding.UTF8.GetString(buffer, len);
    }

    // Homebrew instala enlaces simbólicos (sbin/clamd → Cellar/...); proc_pidpath devuelve la ruta real.
    private static string ResolveFinal(string path)
    {
        try
        {
            return new FileInfo(path).ResolveLinkTarget(returnFinalTarget: true)?.FullName ?? Path.GetFullPath(path);
        }
        catch (IOException)
        {
            return Path.GetFullPath(path);
        }
    }

    [LibraryImport("/usr/lib/libproc.dylib")]
    private static unsafe partial int proc_pidpath(int pid, byte* buffer, uint bufferSize);
}
