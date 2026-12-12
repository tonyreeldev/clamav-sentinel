namespace ClamAVSentinel.Core.Startup;

/// <summary>Inicio con el sistema (spec 5.3). Cada SO lo guarda a su manera; la app solo pide el estado deseado.</summary>
public interface IStartupRegistration
{
    /// <summary>Ruta del ejecutable registrado, o null si no está registrado.</summary>
    string? RegisteredExecutable();

    /// <summary>Registra (o reescribe) el arranque con <paramref name="executablePath"/> y el argumento --background.</summary>
    void Register(string executablePath);

    /// <summary>Quita el registro; no falla si no existía.</summary>
    void Unregister();
}

/// <summary>Resultado de aplicar el ajuste "Iniciar con el sistema".</summary>
public enum StartupSyncResult
{
    Unchanged,
    Registered,
    Updated,
    Removed,
    Failed,
}

public static class StartupSync
{
    /// <summary>Argumento con el que arranca el SO: sin ventana, solo bandeja.</summary>
    public const string BackgroundArgument = "--background";

    /// <summary>
    /// Deja el registro como dice el ajuste. Se llama en cada arranque: si la app cambió de carpeta, la ruta se
    /// reescribe con la actual.
    /// </summary>
    public static StartupSyncResult Apply(IStartupRegistration registration, bool enabled, string executablePath, Action<Exception>? onError = null)
    {
        ArgumentNullException.ThrowIfNull(registration);
        try
        {
            var current = registration.RegisteredExecutable();
            if (!enabled)
            {
                if (current is null)
                    return StartupSyncResult.Unchanged;
                registration.Unregister();
                return StartupSyncResult.Removed;
            }

            ArgumentException.ThrowIfNullOrWhiteSpace(executablePath);
            var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
            if (current is not null && string.Equals(current, executablePath, comparison))
                return StartupSyncResult.Unchanged;
            registration.Register(executablePath);
            return current is null ? StartupSyncResult.Registered : StartupSyncResult.Updated;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException)
        {
            onError?.Invoke(ex);
            return StartupSyncResult.Failed;
        }
    }
}
