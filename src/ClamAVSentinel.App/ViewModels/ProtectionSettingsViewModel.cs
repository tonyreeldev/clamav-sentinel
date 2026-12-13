using System.Collections.ObjectModel;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Exclusions;
using ClamAVSentinel.Core.Paths;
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

    public ObservableCollection<ExclusionRow> Exclusions { get; } = [];

    [ObservableProperty] private string _newPattern = "";
    [ObservableProperty] private string _exclusionError = "";

    public bool HasExclusions => Exclusions.Count > 0;

    /// <summary>Carpetas técnicas para el modo avanzado (vacía sin rutas, p. ej. en el diseñador).</summary>
    public ObservableCollection<TechPath> TechPaths { get; } = [];

    /// <summary>Rutas de la app (para los archivos técnicos); null en pruebas que no las necesitan.</summary>
    public AppPaths? Paths
    {
        get => _paths;
        init { _paths = value; LoadTechPaths(); }
    }

    /// <summary>Carpeta del ClamAV que se usa ahora (el incluido o el instalado).</summary>
    public Func<string?>? EngineFolder
    {
        get => _engineFolder;
        init { _engineFolder = value; LoadTechPaths(); }
    }

    private readonly AppPaths? _paths;
    private readonly Func<string?>? _engineFolder;

    /// <summary>Abre una carpeta en el explorador (lo asigna la app).</summary>
    public Action<string>? OpenFolder { get; set; }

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
    [ObservableProperty] private bool _autoUpdateSignatures;
    [ObservableProperty] private bool _checkAppUpdates;
    [ObservableProperty] private string _autoSigBody = "";

    /// <summary>Actualización de la app (sección en Acerca de); null en pruebas.</summary>
    public AppUpdateViewModel? AppUpdate { get; init; }
    [ObservableProperty] private bool _notificationsEnabled;
    [ObservableProperty] private bool _threatsOnly;

    /// <summary>Tema elegido (Sistema, Claro u Oscuro); la app lo aplica al instante al guardarse.</summary>
    [ObservableProperty] private AppTheme _theme;

    /// <summary>Idioma elegido: "system", "es" o "en" (en los ajustes, "" es seguir al sistema).</summary>
    [ObservableProperty] private string _languageKey = LanguageSystem;

    public const string LanguageSystem = "system";

    /// <summary>El idioma elegido no es el que se está mostrando: se aplica al volver a abrir la app.</summary>
    [ObservableProperty] private bool _languageRestartNeeded;

    private string? _languageAtStart;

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
            AutoUpdateSignatures = s.AutoUpdateSignatures;
            CheckAppUpdates = s.CheckAppUpdates;
            AutoSigBody = Strings.Format("PAutoSigBody", s.SignatureUpdateHours);
            NotificationsEnabled = s.Notifications.Enabled;
            ThreatsOnly = s.Notifications.ThreatsOnly;
            Theme = s.Theme;
            LanguageKey = string.IsNullOrEmpty(s.Language) ? LanguageSystem : LanguageResolver.Resolve(s.Language, System.Globalization.CultureInfo.InvariantCulture);
            // El que se ve ahora (fijado al arrancar), no el del archivo: así se sabe si hace falta reabrir.
            _languageAtStart ??= LanguageResolver.Resolve((Strings.Culture ?? System.Globalization.CultureInfo.CurrentUICulture).Name,
                System.Globalization.CultureInfo.InvariantCulture);
            LanguageRestartNeeded = LanguageResolver.Resolve(s.Language) != _languageAtStart;

            var decision = _protection.Decision;
            ModeNowText = decision is null ? Strings.Get("ProtChecking") : Strings.Format("PModeNow",
                Strings.Get(decision.Mode == EffectiveProtectionMode.Suite ? "ProtModeSuite" : "ProtModeComplement"));

            var effective = decision?.Mode == EffectiveProtectionMode.Suite ? ProtectionModeSetting.Suite : ProtectionModeSetting.Complement;
            Folders.Clear();
            foreach (var folder in _modeFolders(effective))
                Folders.Add(new FolderRow(folder, byMode: true, this));
            foreach (var folder in s.RealTime.ExtraFolders)
                Folders.Add(new FolderRow(folder, byMode: false, this));

            Exclusions.Clear();
            foreach (var pattern in s.Exclusions)
                Exclusions.Add(new ExclusionRow(pattern, this));
            OnPropertyChanged(nameof(HasExclusions));

            LoadTechPaths();
        }
        finally
        {
            _loading = false;
        }
    }

    private void LoadTechPaths()
    {
        {
            TechPaths.Clear();
            if (Paths is { } p)
            {
                TechPaths.Add(new TechPath(Strings.Get("PTechSettings"), p.SettingsFile, p.Root, this));
                TechPaths.Add(new TechPath(Strings.Get("PTechClamAvConfig"), p.ClamAvDir, p.ClamAvDir, this));
                TechPaths.Add(new TechPath(Strings.Get("PTechDatabase"), p.DatabaseDir, p.DatabaseDir, this));
                TechPaths.Add(new TechPath(Strings.Get("PTechLogs"), p.LogsDir, p.LogsDir, this));
                TechPaths.Add(new TechPath(Strings.Get("PTechQuarantine"), p.QuarantineDir, p.QuarantineDir, this));
            }
            if (EngineFolder?.Invoke() is { } engine)
                TechPaths.Add(new TechPath(Strings.Get("PTechEngine"), engine, engine, this));
        }
    }

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (!_loading)
            _settings?.Update(change);
    }

    [RelayCommand]
    private void SetTheme(AppTheme theme)
    {
        Theme = theme;
        Save(s => s with { Theme = theme });
    }

    [RelayCommand]
    private void SetLanguage(string key)
    {
        LanguageKey = key;
        var value = key == LanguageSystem ? "" : key;
        Save(s => s with { Language = value });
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

    partial void OnAutoUpdateSignaturesChanged(bool value) => Save(s => s with { AutoUpdateSignatures = value });

    partial void OnCheckAppUpdatesChanged(bool value) => Save(s => s with { CheckAppUpdates = value });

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

    [RelayCommand]
    private async Task AddExclusionFolderAsync()
    {
        if (_dialogs is not null)
            AddExclusions(await _dialogs.PickFoldersAsync());
    }

    [RelayCommand]
    private async Task AddExclusionFileAsync()
    {
        if (_dialogs is not null)
            AddExclusions(await _dialogs.PickFilesAsync());
    }

    [RelayCommand]
    private void AddPattern()
    {
        if (AddExclusions([NewPattern.Trim()]))
            NewPattern = "";
    }

    /// <summary>Valida y guarda; deja el motivo en <see cref="ExclusionError"/> si alguna no sirve.</summary>
    internal bool AddExclusions(IReadOnlyList<string> patterns)
    {
        if (_settings is null || patterns.Count == 0)
            return false;
        var current = _settings.Current.Exclusions;
        var toAdd = new List<string>();
        foreach (var pattern in patterns)
        {
            if (!ExclusionMatcher.TryValidate(pattern, out var error))
            {
                ExclusionError = Strings.Get(error ?? ExclusionValidationErrors.Empty);
                return false;
            }
            if (current.Concat(toAdd).Contains(pattern, StringComparer.OrdinalIgnoreCase))
            {
                ExclusionError = Strings.Get("PExclDuplicate");
                return false;
            }
            toAdd.Add(pattern);
        }
        ExclusionError = "";
        _settings.Update(s => s with { Exclusions = [.. s.Exclusions, .. toAdd] });
        return true;
    }

    internal void RemoveExclusion(string pattern) =>
        _settings?.Update(s => s with
        {
            Exclusions = s.Exclusions.Where(e => !string.Equals(e, pattern, StringComparison.Ordinal)).ToList(),
        });

    internal void Open(string folder) => OpenFolder?.Invoke(folder);

    internal void RemoveFolder(string folder) =>
        _settings?.Update(s => s with
        {
            RealTime = s.RealTime with
            {
                ExtraFolders = s.RealTime.ExtraFolders.Where(f => !string.Equals(f, folder, StringComparison.OrdinalIgnoreCase)).ToList(),
            },
        });
}

/// <summary>Exclusión de la lista (carpeta, archivo o patrón).</summary>
public sealed class ExclusionRow(string pattern, ProtectionSettingsViewModel owner)
{
    public string Pattern { get; } = pattern;
    public IRelayCommand RemoveCommand { get; } = new RelayCommand(() => owner.RemoveExclusion(pattern));
}

/// <summary>Archivo o carpeta técnica del modo avanzado, con "Abrir carpeta".</summary>
public sealed class TechPath(string label, string path, string folder, ProtectionSettingsViewModel owner)
{
    public string Label { get; } = label;
    public string Path { get; } = path;
    public IRelayCommand OpenCommand { get; } = new RelayCommand(() => owner.Open(folder));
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
