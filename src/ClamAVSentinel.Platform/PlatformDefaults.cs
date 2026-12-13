using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Scheduling;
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
            // Primero el ClamAV que trae el instalador ({app}\clamav, versión probada con la app); después el MSI
            // oficial (winget). ProgramW6432 apunta al Program Files de 64 bits aunque el proceso sea de 32.
            return new[]
                {
                    Path.Combine(AppContext.BaseDirectory, BundledClamAvFolder),
                }
                .Concat(new[]
                    {
                        Environment.GetEnvironmentVariable("ProgramW6432"),
                        Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                    }
                    .Where(d => !string.IsNullOrEmpty(d) && Path.IsPathFullyQualified(d))
                    .Select(d => Path.Combine(d!, "ClamAV")))
                .Where(Path.IsPathFullyQualified)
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

    /// <summary>Carpeta, junto al ejecutable de la app, donde el instalador de Windows deja ClamAV portátil.</summary>
    public const string BundledClamAvFolder = "clamav";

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

    /// <summary>
    /// Notificador del SO (spec 5.5): toast en Windows (solo en el destino <c>net10.0-windows10.0.19041.0</c>; el
    /// destino <c>net10.0</c> no tiene WinRT y devuelve el nulo), osascript en macOS y nulo en el resto.
    /// </summary>
    /// <param name="processRunner">Para osascript en macOS; si es null se usa <see cref="ProcessRunner"/>.</param>
    public static INotifier CreateNotifier(IProcessRunner? processRunner = null)
    {
#if WINDOWS
        if (OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
        {
            return new WindowsToastNotifier();
        }
#endif
        if (OperatingSystem.IsMacOS())
        {
            return new MacOsascriptNotifier(processRunner ?? new ProcessRunner());
        }
        return new NullNotifier();
    }

    /// <summary>Tareas del SO para los análisis programados (spec 5.2). Linux: todavía no soportado (etapa 4).</summary>
    public static ISchedulerBackend CreateSchedulerBackend(IProcessRunner? runner = null)
    {
        runner ??= new ProcessRunner();
        if (OperatingSystem.IsWindows())
        {
            return new WindowsSchedulerBackend(runner);
        }
        if (OperatingSystem.IsMacOS())
        {
            return new MacSchedulerBackend(runner);
        }
        return new UnsupportedSchedulerBackend();
    }
}

/// <summary>Sin verificación posible (Linux por ahora): nunca reutiliza, siempre arranca uno propio.</summary>
public sealed class NeverTrustClamdOwnershipVerifier : IClamdOwnershipVerifier
{
    public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory) => false;
}
