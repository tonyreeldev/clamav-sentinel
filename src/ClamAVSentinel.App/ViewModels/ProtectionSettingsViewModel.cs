using System.Collections.ObjectModel;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>
/// Pantalla "Protección y ajustes" (lo mínimo de la etapa 2): modo, tiempo real y su nivel, carpetas vigiladas, USB,
/// inicio con el sistema, cerrar a la bandeja y notificaciones. Cada cambio se guarda al momento; la protección lo
/// aplica sola al recibir <see cref="SettingsStore.Changed"/>.
/// </summary>
public partial class ProtectionSettingsViewModel : PageViewModel
{
    private readonly SettingsStore? _settings;
    private readonly IProtectionControl? _protection;
    private readonly IDialogs? _dialogs;
    private readonly Func<ProtectionModeSetting, IReadOnlyList<string>> _modeFolders = RealTimeFolders.DefaultFolders;
    private bool _loading;

    public ProtectionSettingsViewModel() { }

    public ProtectionSettingsViewModel(SettingsStore settings, IProtectionControl protection, IDialogs dialogs,
        Func<ProtectionModeSetting, IReadOnlyList<string>>? modeFolders = null, Action<Action>? post = null)
    {
        _settings = settings;
        _protection = protection;
        _dialogs = dialogs;
        _modeFolders = modeFolders ?? RealTimeFolders.DefaultFolders;
        post ??= a => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        settings.Changed += (_, _) => post(Load);
        protection.Changed += (_, _) => post(Load);
        Levels =
        [
            new(RealTimeLevel.Safe, "LevelSafe"),
            new(RealTimeLevel.Balanced, "LevelBalanced"),
            new(RealTimeLevel.Strict, "LevelStrict"),
            new(RealTimeLevel.Expert, "LevelExpert"),
        ];
        Load();
    }

    public override string Title => Strings.Get("PageProtectionTitle");
    public override string IconKey => "tune";
    public override string NavTitle => Strings.Get("NavProtection");

    public IReadOnlyList<LevelOption> Levels { get; } = [];

    /// <summary>Abre un enlace en el navegador (lo asigna la app).</summary>
    public Action<string>? OpenUrl { get; set; }

    /// <summary>Vuelve a mostrar la bienvenida (lo asigna la app).</summary>
    public Func<Task>? ShowWelcome { get; set; }

    public string AboutText => Strings.Format("AboutBody", AppLinks.Version);

    [RelayCommand]
    private void OpenKofi() => OpenUrl?.Invoke(AppLinks.Kofi);

    [RelayCommand]
    private Task ShowWelcomeAgainAsync() => ShowWelcome?.Invoke() ?? Task.CompletedTask;
    public ObservableCollection<FolderRow> Folders { get; } = [];

    [ObservableProperty] private ProtectionModeSetting _mode;
    [ObservableProperty] private string _modeNowText = "";
    [ObservableProperty] private bool _realTimeEnabled;
    [ObservableProperty] private LevelOption? _selectedLevel;
    [ObservableProperty] private bool _watchUsb;
    [ObservableProperty] private bool _startWithSystem;
    [ObservableProperty] private bool _isDevelopment;
    [ObservableProperty] private bool _closeToTray;
    [ObservableProperty] private bool _notificationsEnabled;
    [ObservableProperty] private bool _threatsOnly;

    private void Load()
    {
        if (_settings is null || _protection is null)
            return;
        _loading = true;
        try
        {
            var s = _settings.Current;
            Mode = s.ProtectionMode;
            RealTimeEnabled = s.RealTime.Enabled;
            SelectedLevel = Levels.FirstOrDefault(l => l.Level == s.RealTime.Level);
            WatchUsb = s.RealTime.WatchRemovableDrives;
            StartWithSystem = s.StartWithSystem;
            IsDevelopment = _protection.IsDevelopment;
            CloseToTray = s.CloseToTray;
            NotificationsEnabled = s.Notifications.Enabled;
            ThreatsOnly = s.Notifications.ThreatsOnly;

            var decision = _protection.Decision;
            ModeNowText = decision is null ? Strings.Get("ProtChecking") : Strings.Format("PModeNow",
                Strings.Get(decision.Mode == EffectiveProtectionMode.Suite ? "ProtModeSuite" : "ProtModeComplement"));

            var effective = decision?.Mode == EffectiveProtectionMode.Suite ? ProtectionModeSetting.Suite : ProtectionModeSetting.Complement;
            Folders.Clear();
            foreach (var folder in _modeFolders(effective))
                Folders.Add(new FolderRow(folder, byMode: true, this));
            foreach (var folder in s.RealTime.ExtraFolders)
                Folders.Add(new FolderRow(folder, byMode: false, this));
        }
        finally
        {
            _loading = false;
        }
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (!_loading)
            _settings?.Update(change);
    }

    [RelayCommand]
    private void SetMode(ProtectionModeSetting mode)
    {
        Mode = mode;
        Save(s => s with { ProtectionMode = mode });
    }

    partial void OnRealTimeEnabledChanged(bool value) => Save(s => s with { RealTime = s.RealTime with { Enabled = value } });

    partial void OnSelectedLevelChanged(LevelOption? value)
    {
        foreach (var level in Levels)
            level.IsSelected = level == value;
        if (value is not null)
            Save(s => s with { RealTime = s.RealTime with { Level = value.Level } });
    }

    [RelayCommand]
    private void SelectLevel(LevelOption option) => SelectedLevel = option;

    partial void OnWatchUsbChanged(bool value) => Save(s => s with { RealTime = s.RealTime with { WatchRemovableDrives = value } });

    partial void OnStartWithSystemChanged(bool value) => Save(s => s with { StartWithSystem = value });

    partial void OnCloseToTrayChanged(bool value) => Save(s => s with { CloseToTray = value });

    partial void OnNotificationsEnabledChanged(bool value) => Save(s => s with { Notifications = s.Notifications with { Enabled = value } });

    partial void OnThreatsOnlyChanged(bool value) => Save(s => s with { Notifications = s.Notifications with { ThreatsOnly = value } });

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (_dialogs is null || _settings is null)
            return;
        var picked = await _dialogs.PickFoldersAsync();
        if (picked.Count == 0)
            return;
        _settings.Update(s =>
        {
            var extra = s.RealTime.ExtraFolders.ToList();
            extra.AddRange(picked.Where(p => !extra.Contains(p, StringComparer.OrdinalIgnoreCase)));
            return s with { RealTime = s.RealTime with { ExtraFolders = extra } };
        });
    }

    internal void RemoveFolder(string folder) =>
        _settings?.Update(s => s with
        {
            RealTime = s.RealTime with
            {
                ExtraFolders = s.RealTime.ExtraFolders.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList(),
            },
        });
}

/// <summary>Nivel del tiempo real con su nombre y qué revisa.</summary>
public sealed partial class LevelOption(RealTimeLevel level, string key) : ObservableObject
{
    public RealTimeLevel Level { get; } = level;
    public string Name => Strings.Get(key);
    public string Body => Strings.Get(key + "Body");

    [ObservableProperty] private bool _isSelected;
}

/// <summary>Carpeta vigilada: las del modo no se pueden quitar (se cambian con el modo).</summary>
public sealed class FolderRow(string path, bool byMode, ProtectionSettingsViewModel owner)
{
    public string Path { get; } = path;
    public bool ByMode { get; } = byMode;
    public bool CanRemove => !ByMode;
    public IRelayCommand RemoveCommand { get; } = new RelayCommand(() => owner.RemoveFolder(path));
}
