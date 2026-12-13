using ClamAVSentinel.Core.Engine.Signatures;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Core.Updates;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Busca firmas nuevas solo, cada <see cref="AppSettings.SignatureUpdateHours"/> horas, mientras la app esté abierta
/// (también en la bandeja). En silencio si va bien; avisa tras <see cref="SignatureSchedule.FailuresBeforeWarning"/>
/// fallos seguidos. El tiempo real sigue durante la descarga: clamd recarga las firmas al terminar.
/// </summary>
public sealed class SignatureAutoUpdater : IDisposable
{
    private readonly SettingsStore _settings;
    private readonly Func<Task<UpdateResult?>> _runUpdate;
    private readonly Func<bool> _canRun;
    private readonly Action<AppNotification> _notify;
    private readonly Func<DateTimeOffset> _now;
    private readonly CancellationTokenSource _stop = new();
    private DateTimeOffset? _lastAttempt;
    private bool _lastFailed;
    private bool _warned;

    public SignatureAutoUpdater(SettingsStore settings, HistoryStore? history, Func<Task<UpdateResult?>> runUpdate,
        Func<bool> canRun, Action<AppNotification> notify, Func<DateTimeOffset>? now = null)
    {
        _settings = settings;
        _runUpdate = runUpdate;
        _canRun = canRun;
        _notify = notify;
        _now = now ?? (() => DateTimeOffset.Now);
        // El último intento sale del historial: cerrar y abrir la app no fuerza una descarga.
        var recent = history?.Query(kinds: [HistoryKind.SignatureUpdate, HistoryKind.SignatureUpdateFailed]).Entries ?? [];
        if (recent.Count > 0)
        {
            var last = recent.MaxBy(e => e.Timestamp)!;
            _lastAttempt = last.Timestamp;
            _lastFailed = last.Kind == HistoryKind.SignatureUpdateFailed;
            ConsecutiveFailures = recent.OrderByDescending(e => e.Timestamp)
                .TakeWhile(e => e.Kind == HistoryKind.SignatureUpdateFailed).Count();
            _warned = ConsecutiveFailures >= SignatureSchedule.FailuresBeforeWarning;
        }
    }

    public int ConsecutiveFailures { get; private set; }

    /// <summary>Revisa cada 10 minutos si ya toca (la primera, a los 2 minutos de abrir).</summary>
    public void Start() => _ = LoopAsync();

    private async Task LoopAsync()
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(2), _stop.Token);
            using var timer = new PeriodicTimer(TimeSpan.FromMinutes(10));
            do
            {
                await TickAsync();
            }
            while (await timer.WaitForNextTickAsync(_stop.Token));
        }
        catch (OperationCanceledException)
        {
        }
    }

    /// <summary>Una revisión: actualiza si está activado, toca y no hay otra descarga en curso.</summary>
    public async Task TickAsync()
    {
        var s = _settings.Current;
        if (!s.AutoUpdateSignatures || !_canRun()
            || !SignatureSchedule.IsDue(_lastAttempt, _lastFailed, s.SignatureUpdateHours, _now()))
            return;
        _lastAttempt = _now();
        UpdateResult? result;
        try
        {
            result = await _runUpdate();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Firmas automáticas: " + ex);
            result = new UpdateResult.Failed(ex.Message, null);
        }
        if (result is null)
            return;
        _lastFailed = result is UpdateResult.Failed;
        if (!_lastFailed)
        {
            ConsecutiveFailures = 0;
            _warned = false;
            return;
        }
        ConsecutiveFailures++;
        if (ConsecutiveFailures >= SignatureSchedule.FailuresBeforeWarning && !_warned)
        {
            _warned = true;
            _notify(new AppNotification(Strings.Get("NotifySigAutoFailedTitle"),
                Strings.Format("NotifySigAutoFailedBody", ((UpdateResult.Failed)result).Reason),
                NotificationSeverity.Warning, "page=history"));
        }
    }

    public void Dispose()
    {
        _stop.Cancel();
        _stop.Dispose();
    }
}
