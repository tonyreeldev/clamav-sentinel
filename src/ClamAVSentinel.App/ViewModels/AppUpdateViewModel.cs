using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Core.Updates;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>
/// Actualización de la app: estado, aviso en el panel y en Acerca de, "Buscar ahora" e "Instalar". Revisa al abrir
/// (al minuto) y una vez al día si <see cref="AppSettings.CheckAppUpdates"/> está activado.
/// </summary>
public partial class AppUpdateViewModel : ObservableObject
{
    private readonly Func<CancellationToken, Task<AppRelease?>> _check;
    private readonly Func<AppRelease, CancellationToken, Task<string>>? _download;
    private readonly SettingsStore? _settings;
    private string? _notifiedVersion;

    /// <summary>Solo para el diseñador.</summary>
    public AppUpdateViewModel() => _check = _ => Task.FromResult<AppRelease?>(null);

    public AppUpdateViewModel(Func<CancellationToken, Task<AppRelease?>> check,
        Func<AppRelease, CancellationToken, Task<string>>? download, SettingsStore? settings)
    {
        _check = check;
        _download = download;
        _settings = settings;
    }

    /// <summary>Abre un enlace (lo asigna la app).</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>Ejecuta el instalador descargado y cierra la app (lo asigna la app).</summary>
    public Func<string, Task>? Install { get; set; }

    /// <summary>Muestra la notificación del sistema (lo asigna la app).</summary>
    public Action<AppNotification>? Notify { get; set; }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsAvailable), nameof(AvailableTitle), nameof(CanInstall))]
    private AppRelease? _available;

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(CheckNowCommand), nameof(InstallUpdateCommand))]
    private bool _isBusy;

    [ObservableProperty] private string _statusText = "";

    public bool IsAvailable => Available is not null;

    public string AvailableTitle => Available is null ? "" : Strings.Format("UpdAvailableTitle", Available.Version);

    /// <summary>Se instala sola solo si la publicación trae instalador con su suma SHA-256.</summary>
    public bool CanInstall => Available is { InstallerUrl: not null, ChecksumUrl: not null } && _download is not null;

    /// <summary>Una revisión. <paramref name="manual"/> = el usuario pulsó "Buscar ahora" (muestra "al día" o el error).</summary>
    public async Task CheckAsync(bool manual, CancellationToken ct = default)
    {
        if (IsBusy || (!manual && _settings?.Current.CheckAppUpdates == false))
            return;
        IsBusy = true;
        StatusText = manual ? Strings.Get("UpdChecking") : StatusText;
        try
        {
            Available = await _check(ct);
            StatusText = Available is null ? (manual ? Strings.Format("UpdUpToDate", AppLinks.Version) : "") : "";
            if (Available is { } r && r.Version != _notifiedVersion)
            {
                _notifiedVersion = r.Version;
                Notify?.Invoke(new AppNotification(Strings.Format("UpdAvailableTitle", r.Version),
                    Strings.Get("UpdAvailableBody"), NotificationSeverity.Info));
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
        {
            System.Diagnostics.Trace.WriteLine("Actualización de la app: " + ex.Message);
            if (manual)
                StatusText = Strings.Get("UpdCheckFailed");
        }
        finally
        {
            IsBusy = false;
        }
    }

    /// <summary>Revisa al minuto de abrir y luego una vez al día.</summary>
    public void StartPeriodic(CancellationToken ct) => _ = LoopAsync(ct);

    private async Task LoopAsync(CancellationToken ct)
    {
        try
        {
            await Task.Delay(TimeSpan.FromMinutes(1), ct);
            using var timer = new PeriodicTimer(TimeSpan.FromHours(24));
            do
            {
                await CheckAsync(manual: false, ct);
            }
            while (await timer.WaitForNextTickAsync(ct));
        }
        catch (OperationCanceledException)
        {
        }
    }

    private bool NotBusy() => !IsBusy;

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private Task CheckNow() => CheckAsync(manual: true);

    [RelayCommand(CanExecute = nameof(NotBusy))]
    private async Task InstallUpdate()
    {
        if (Available is not { } release)
            return;
        if (!CanInstall || Install is null)
        {
            OpenUrl?.Invoke(release.PageUrl);
            return;
        }
        IsBusy = true;
        StatusText = Strings.Format("UpdDownloading", release.Version);
        try
        {
            var path = await _download!(release, CancellationToken.None);
            StatusText = Strings.Get("UpdInstalling");
            await Install(path);
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Instalar actualización: " + ex);
            StatusText = Strings.Format("UpdInstallFailed", ex.Message);
        }
        finally
        {
            IsBusy = false;
        }
    }

    [RelayCommand]
    private void ViewNotes()
    {
        if (Available is { } r)
            OpenUrl?.Invoke(r.PageUrl);
    }
}
