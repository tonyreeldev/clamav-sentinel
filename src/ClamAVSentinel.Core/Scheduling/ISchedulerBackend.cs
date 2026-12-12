using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scheduling;

/// <summary>
/// Tareas del SO que lanzan los análisis programados (spec 5.2). Cada tarea solo guarda el Id y ejecuta
/// <c>&lt;exe&gt; --scheduled &lt;id&gt;</c>; el resto de los datos se lee de los ajustes al ejecutarse.
/// </summary>
public interface ISchedulerBackend
{
    /// <summary>
    /// Ids de las tareas PROPIAS que hay en el SO (solo las de nuestra carpeta o prefijo; nunca las ajenas).
    /// </summary>
    Task<IReadOnlyList<Guid>> ListAsync();

    /// <summary>Crea la tarea o la reemplaza si ya existe. <paramref name="exePath"/> debe ser absoluta.</summary>
    /// <exception cref="SchedulerException">El comando del SO falló.</exception>
    Task CreateOrUpdateAsync(ScheduledScanSettings schedule, string exePath);

    /// <summary>Borra la tarea propia con ese Id.</summary>
    /// <exception cref="SchedulerException">El comando del SO falló.</exception>
    Task DeleteAsync(Guid id);
}

/// <summary>Falla de un comando del programador del SO (schtasks, launchctl). El mensaje ya está traducido.</summary>
public sealed class SchedulerException : Exception
{
    public SchedulerException()
    {
    }

    public SchedulerException(string message)
        : base(message)
    {
    }

    public SchedulerException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}
