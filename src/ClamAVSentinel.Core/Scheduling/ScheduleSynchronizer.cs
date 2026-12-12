using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scheduling;

/// <summary>Qué se intentó hacer con un elemento al sincronizar.</summary>
public enum ScheduleSyncOperation
{
    /// <summary>No estaba en el SO y se creó.</summary>
    Create,

    /// <summary>Ya estaba en el SO y se reemplazó con los datos actuales.</summary>
    Update,

    /// <summary>Estaba en el SO pero está desactivado, es inválido o ya no existe en los ajustes (huérfano propio).</summary>
    Delete,

    /// <summary>Los datos del análisis son inválidos: no se registra (y si estaba en el SO, se borra aparte).</summary>
    Invalid,

    /// <summary>No se pudo leer la lista del SO (Id vacío). Se crea/actualiza igual, pero no se borra nada.</summary>
    List,
}

/// <summary>Resultado de un elemento. <see cref="Error"/> nulo = salió bien.</summary>
public sealed record ScheduleSyncItemResult(Guid Id, ScheduleSyncOperation Operation, string? Error)
{
    public bool Succeeded => Error is null;
}

/// <summary>
/// Ajusta las tareas del SO a los ajustes: crea o actualiza los análisis activos y válidos, y borra los desactivados,
/// los inválidos y los huérfanos propios. Las tareas ajenas no se ven porque <see cref="ISchedulerBackend.ListAsync"/>
/// solo devuelve las nuestras. Una falla no corta el resto: se informa por elemento.
/// </summary>
public static class ScheduleSynchronizer
{
    public static async Task<IReadOnlyList<ScheduleSyncItemResult>> SyncAsync(
        IReadOnlyList<ScheduledScanSettings> schedules,
        ISchedulerBackend backend,
        string exePath)
    {
        ArgumentNullException.ThrowIfNull(schedules);
        ArgumentNullException.ThrowIfNull(backend);
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);

        var results = new List<ScheduleSyncItemResult>();

        HashSet<Guid>? existing = null;
        try
        {
            existing = [.. await backend.ListAsync().ConfigureAwait(false)];
        }
        catch (Exception ex)
        {
            results.Add(new ScheduleSyncItemResult(Guid.Empty, ScheduleSyncOperation.List, ex.Message));
        }

        // Si hay Ids repetidos manda el primero (el resto no se registra dos veces).
        var seen = new HashSet<Guid>();
        var wanted = new HashSet<Guid>();
        foreach (var schedule in schedules)
        {
            if (schedule is null || !seen.Add(schedule.Id))
                continue;

            if (!schedule.IsValid)
            {
                results.Add(new ScheduleSyncItemResult(
                    schedule.Id, ScheduleSyncOperation.Invalid, Strings.Format("SchedulerInvalidSchedule", schedule.Id)));
                continue;
            }
            if (!schedule.Enabled)
                continue;

            wanted.Add(schedule.Id);
            // Sin lista del SO no se sabe si existía; se informa como creación.
            var operation = existing?.Contains(schedule.Id) == true ? ScheduleSyncOperation.Update : ScheduleSyncOperation.Create;
            results.Add(await RunAsync(schedule.Id, operation, () => backend.CreateOrUpdateAsync(schedule, exePath)).ConfigureAwait(false));
        }

        if (existing is not null)
        {
            // Desactivados, inválidos y huérfanos propios: todo lo nuestro que no se quiere.
            foreach (var id in existing.Where(id => !wanted.Contains(id)).Order())
            {
                results.Add(await RunAsync(id, ScheduleSyncOperation.Delete, () => backend.DeleteAsync(id)).ConfigureAwait(false));
            }
        }

        return results;
    }

    private static async Task<ScheduleSyncItemResult> RunAsync(Guid id, ScheduleSyncOperation operation, Func<Task> action)
    {
        try
        {
            await action().ConfigureAwait(false);
            return new ScheduleSyncItemResult(id, operation, null);
        }
        catch (Exception ex)
        {
            return new ScheduleSyncItemResult(id, operation, ex.Message);
        }
    }
}
