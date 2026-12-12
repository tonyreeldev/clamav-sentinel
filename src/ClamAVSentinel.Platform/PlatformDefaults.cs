using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform;

/// <summary>Valores por SO que el núcleo recibe inyectados (carpetas de ClamAV, verificador de clamd).</summary>
public static class PlatformDefaults
{
    /// <summary>Carpetas conocidas de ClamAV, en orden de preferencia (spec 4.1). Siempre absolutas.</summary>
    public static IReadOnlyList<string> ClamAvCandidateDirectories()
    {
        if (OperatingSystem.IsWindows())
        {
            // MSI oficial (winget). ProgramW6432 apunta al Program Files de 64 bits aunque el proceso sea de 32.
            return new[]
                {
                    Environment.GetEnvironmentVariable("ProgramW6432"),
                    Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                }
                .Where(d => !string.IsNullOrEmpty(d) && Path.IsPathFullyQualified(d))
                .Select(d => Path.Combine(d!, "ClamAV"))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }
        if (OperatingSystem.IsMacOS())
        {
            // Homebrew (Apple Silicon e Intel) y MacPorts; clamd suele estar en sbin.
            return
            [
                "/opt/homebrew/bin", "/opt/homebrew/sbin",
                "/usr/local/bin", "/usr/local/sbin",
                "/opt/local/bin", "/opt/local/sbin",
            ];
        }
        // Linux: etapa futura; rutas mínimas sin probar.
        return ["/usr/bin", "/usr/sbin", "/usr/local/bin", "/usr/local/sbin"];
    }

    public static string ExecutableExtension => OperatingSystem.IsWindows() ? ".exe" : string.Empty;

    /// <summary>Localizador con las carpetas del SO y el PATH real como último recurso.</summary>
    public static IClamAvLocator CreateClamAvLocator() =>
        new ClamAvLocator(ClamAvCandidateDirectories(), Environment.GetEnvironmentVariable("PATH"), ExecutableExtension);

    /// <summary>clamd en Windows solo admite TCP; en macOS/Linux se usa socket Unix privado.</summary>
    public static bool ClamdUsesUnixSocket => !OperatingSystem.IsWindows();

    public static IClamdOwnershipVerifier CreateClamdOwnershipVerifier()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsClamdOwnershipVerifier();
        }
        if (OperatingSystem.IsMacOS())
        {
            return new MacClamdOwnershipVerifier();
        }
        return new NeverTrustClamdOwnershipVerifier();
    }

    /// <summary>Inicio con el sistema; null donde aún no hay implementación (Linux, etapa 4).</summary>
    public static Core.Startup.IStartupRegistration? CreateStartupRegistration()
    {
        if (OperatingSystem.IsWindows())
            return new WindowsStartupRegistration();
        if (OperatingSystem.IsMacOS())
            return new MacStartupRegistration();
        return null;
    }

    /// <summary>Sonda de la protección del equipo (spec 5.0). Linux, por ahora, como macOS: sin antivirus del sistema.</summary>
    public static IProtectionProbe CreateProtectionProbe()
    {
        if (OperatingSystem.IsWindows())
        {
            return new WindowsProtectionProbe();
        }
        return new MacProtectionProbe();
    }
}

/// <summary>Sin verificación posible (Linux por ahora): nunca reutiliza, siempre arranca uno propio.</summary>
public sealed class NeverTrustClamdOwnershipVerifier : IClamdOwnershipVerifier
{
    public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory) => false;
}
