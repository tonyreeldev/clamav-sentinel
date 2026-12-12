namespace ClamAVSentinel.Core.Paths;

/// <summary>
/// Carpetas de datos por usuario (spec, sección 3). Todo vive bajo una raíz sin permisos de administrador.
/// </summary>
public sealed class AppPaths
{
    /// <summary>Nombre de la carpeta en Windows y macOS.</summary>
    public const string FolderName = "ClamAVSentinel";

    /// <summary>Nombre de la carpeta en Linux (convención XDG en minúsculas).</summary>
    public const string LinuxFolderName = "clamav-sentinel";

    /// <summary>Permite usar una raíz explícita (pruebas, modo portátil).</summary>
    public AppPaths(string root)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(root);
        Root = Path.GetFullPath(root);
    }

    public string Root { get; }

    public string SettingsFile => Path.Combine(Root, "settings.json");

    public string HistoryDir => Path.Combine(Root, "history");

    public string LogsDir => Path.Combine(Root, "logs");

    /// <summary>Firmas y freshclam.conf/clamd.conf propios.</summary>
    public string ClamAvDir => Path.Combine(Root, "clamav");

    public string DatabaseDir => Path.Combine(ClamAvDir, "database");

    public string QuarantineDir => Path.Combine(Root, "quarantine");

    /// <summary>Rutas del usuario actual según el sistema operativo.</summary>
    public static AppPaths ForCurrentUser() => new(DefaultRoot());

    /// <summary>Crea todas las carpetas; es idempotente.</summary>
    public void EnsureCreated()
    {
        foreach (var dir in new[] { Root, HistoryDir, LogsDir, ClamAvDir, DatabaseDir, QuarantineDir })
            Directory.CreateDirectory(dir);
    }

    internal static string DefaultRoot()
    {
        if (OperatingSystem.IsWindows())
        {
            // Local y no Roaming: la cuarentena y las firmas pesan y no deben viajar con el perfil.
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, FolderName);
        }

        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", FolderName);

        return Path.Combine(LinuxDataHome(Environment.GetEnvironmentVariable("XDG_DATA_HOME"), home), LinuxFolderName);
    }

    /// <summary>XDG exige ignorar valores vacíos o relativos y usar ~/.local/share.</summary>
    internal static string LinuxDataHome(string? xdgDataHome, string home) =>
        !string.IsNullOrWhiteSpace(xdgDataHome) && Path.IsPathRooted(xdgDataHome)
            ? xdgDataHome
            : Path.Combine(home, ".local", "share");
}
