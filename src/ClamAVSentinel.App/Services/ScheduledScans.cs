using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Platform;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Análisis programados de verdad (spec 5.2, tarea 11): la tarea del SO lanza <c>--scheduled &lt;id&gt;</c>; con la app
/// abierta el análisis corre en ella (y se ve en la pantalla Análisis), sin la app corre sin ventana. En los dos
/// casos es el mismo <see cref="ScanCoordinator"/>: historial, log, acción configurada y notificación.
/// </summary>
public static class ScheduledScans
{
    /// <summary>Códigos de salida del modo sin ventana.</summary>
    public const int ExitOk = 0;
    public const int ExitFailed = 1;
    public const int ExitNotFound = 2;

    /// <summary>Pedido del análisis con su acción (cuarentena o solo informar); null si los datos no sirven.</summary>
    public static ScanRequest? BuildRequest(ScheduledScanSettings schedule)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var request = schedule.Type switch
        {
            ScanType.Quick => ScanRequest.Quick(scheduled: true),
            ScanType.Full => ScanRequest.Full(scheduled: true),
            ScanType.Custom when schedule.Paths.Count > 0 => ScanRequest.Custom(schedule.Paths, recursive: true, scheduled: true),
            _ => null,
        };
        return request is null ? null : request with { AutoQuarantine = schedule.Action == ScheduledAction.Quarantine };
    }

    /// <summary>Busca el análisis; <paramref name="error"/> explica por qué no se corre (no existe o está apagado).</summary>
    public static ScanRequest? Find(AppSettings settings, Guid id, out string? error, out bool notFound)
    {
        ArgumentNullException.ThrowIfNull(settings);
        var schedule = settings.Schedules.FirstOrDefault(s => s.Id == id);
        notFound = schedule is null;
        if (schedule is null)
        {
            error = Strings.Format("ScheduledNotFound", id);
            return null;
        }
        if (!schedule.Enabled)
        {
            error = Strings.Format("ScheduledDisabled", id);
            return null;
        }
        var request = BuildRequest(schedule);
        error = request is null ? Strings.Format("SchedulerInvalidSchedule", id) : null;
        return request;
    }

    /// <summary>Notificación con el resultado; null si el usuario no la quiere (apagadas, o solo amenazas y salió limpio).</summary>
    public static AppNotification? ResultNotification(ScanResult result, NotificationSettings settings)
    {
        ArgumentNullException.ThrowIfNull(result);
        ArgumentNullException.ThrowIfNull(settings);
        if (!settings.Enabled)
            return null;
        if (result.State == ScanState.Failed)
        {
            return new AppNotification(Strings.Get("NotifyScheduledFailedTitle"), result.FailureMessage ?? "", NotificationSeverity.Warning, "page=history");
        }
        if (result.ThreatsFound > 0)
        {
            var quarantined = result.Quarantine?.Succeeded.Count ?? 0;
            return new AppNotification(
                Strings.Format("NotifyScheduledThreatsTitle", result.ThreatsFound),
                Strings.Format("NotifyScheduledThreatsBody", Format.Number(result.FilesScanned), quarantined),
                NotificationSeverity.Threat,
                "page=quarantine");
        }
        if (settings.ThreatsOnly || result.State != ScanState.Completed)
            return null;
        return new AppNotification(
            Strings.Get("NotifyScheduledCleanTitle"),
            Strings.Format("NotifyScheduledCleanBody", Format.Number(result.FilesScanned)),
            NotificationSeverity.Info,
            "page=history");
    }

    /// <summary>
    /// Sin ventana: corre el análisis, espera el resultado, avisa y apaga el clamd propio. Si el análisis ya no existe,
    /// resincroniza el programador para quitar la tarea huérfana. Devuelve el código de salida.
    /// </summary>
    /// <param name="appIsRunning">
    /// ¿Está abierta la app? Al terminar se pregunta: si lo está, clamd se deja vivo (puede ser el mismo que usa ella,
    /// compartido por clamd.instance.json) y lo apaga ella al salir.
    /// </param>
    public static async Task<int> RunHeadlessAsync(AppServices services, INotifier notifier, Guid id, string? exePath, Func<bool>? appIsRunning = null)
    {
        ArgumentNullException.ThrowIfNull(services);
        ArgumentNullException.ThrowIfNull(notifier);
        try
        {
            var settings = services.Settings.Current;
            var request = Find(settings, id, out var error, out var notFound);
            if (request is null)
            {
                Console.Error.WriteLine(error);
                if (notFound && !string.IsNullOrEmpty(exePath))
                {
                    await ScheduleSynchronizer.SyncAsync(settings.Schedules, PlatformDefaults.CreateSchedulerBackend(services.Engine.Runner), exePath);
                }
                return notFound ? ExitNotFound : ExitOk;
            }

            // Si clamd no arranca, la sesión sigue con clamscan y lo deja explicado en el resultado.
            await services.Engine.EnsureClamdAsync();
            var started = services.Scans.TryStart(request);
            if (!started.Started)
            {
                Console.Error.WriteLine(started.Error);
                ShowIf(notifier, settings.Notifications, Strings.Get("NotifyScheduledFailedTitle"), started.Error ?? "");
                return ExitFailed;
            }

            var result = await started.Session!.Completion;
            if (ResultNotification(result, settings.Notifications) is { } notification)
                notifier.Show(notification);
            return result.State == ScanState.Failed ? ExitFailed : ExitOk;
        }
        finally
        {
            if (appIsRunning?.Invoke() == true)
                services.Engine.Detach();
            else
                await services.Engine.DisposeAsync();
        }
    }

    private static void ShowIf(INotifier notifier, NotificationSettings settings, string title, string body)
    {
        if (settings.Enabled)
            notifier.Show(new AppNotification(title, body, NotificationSeverity.Warning, "page=history"));
    }
}
