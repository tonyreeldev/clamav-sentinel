using System.Collections.ObjectModel;
using System.Globalization;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>
/// Pantalla "Programador": análisis programados con su próximo inicio; crear, editar, borrar, activar y "Ejecutar
/// ahora". Los cambios se guardan en ajustes y <see cref="ProtectionService"/> los lleva al programador del SO.
/// </summary>
public partial class SchedulerViewModel : PageViewModel
{
    private readonly SettingsStore? _settings;
    private readonly IDialogs? _dialogs;
    private readonly Func<Guid, Task<string?>>? _runNow;
    private readonly Func<DateTimeOffset> _now;
    private readonly TimeZoneInfo _zone;

    public SchedulerViewModel() : this(null!, null!, null!) { }

    public SchedulerViewModel(SettingsStore settings, IDialogs dialogs, Func<Guid, Task<string?>> runNow,
        Func<DateTimeOffset>? now = null, TimeZoneInfo? zone = null, Action<Action>? post = null)
    {
        _settings = settings;
        _dialogs = dialogs;
        _runNow = runNow;
        _now = now ?? (() => DateTimeOffset.Now);
        _zone = zone ?? TimeZoneInfo.Local;
        if (settings is null)
            return;
        post ??= a => Avalonia.Threading.Dispatcher.UIThread.Post(a);
        settings.Changed += (_, _) => post(Refresh);
        Refresh();
    }

    public override string Title => Strings.Get("PageSchedulerTitle");
    public override string IconKey => "schedule";
    public override string NavTitle => Strings.Get("NavScheduler");

    public override IReadOnlyList<HeaderAction> HeaderActions => [new(Strings.Get("SchNew"), NewCommand, "primary")];

    public ObservableCollection<ScheduleRowViewModel> Rows { get; } = [];

    [ObservableProperty] private ScheduleEditorViewModel? _editor;
    [ObservableProperty] private string _message = "";

    public bool IsEmpty => Rows.Count == 0 && Editor is null;

    partial void OnEditorChanged(ScheduleEditorViewModel? value) => OnPropertyChanged(nameof(IsEmpty));

    public void Refresh()
    {
        if (_settings is null)
            return;
        var now = _now();
        Rows.Clear();
        foreach (var s in _settings.Current.Schedules)
            Rows.Add(new ScheduleRowViewModel(s, s.Enabled ? NextRunCalculator.Next(s, now, _zone) : null, this));
        OnPropertyChanged(nameof(IsEmpty));
    }

    [RelayCommand]
    private void New()
    {
        Message = "";
        Editor = new ScheduleEditorViewModel(ScheduleDefaults.NewFor(TimeZoneInfo.ConvertTime(_now(), _zone).DateTime), isNew: true, _dialogs);
    }

    internal void Edit(ScheduledScanSettings schedule)
    {
        Message = "";
        Editor = new ScheduleEditorViewModel(schedule, isNew: false, _dialogs);
    }

    [RelayCommand]
    private void CancelEdit() => Editor = null;

    [RelayCommand]
    private void Save()
    {
        if (_settings is null || Editor is null || !Editor.Validate())
            return;
        var edited = Editor.ToSettings();
        _settings.Update(s =>
        {
            var list = s.Schedules.ToList();
            var index = list.FindIndex(x => x.Id == edited.Id);
            if (index >= 0)
                list[index] = edited;
            else
                list.Add(edited);
            return s with { Schedules = list };
        });
        Editor = null;
        Refresh();
    }

    internal async Task DeleteAsync(ScheduledScanSettings schedule)
    {
        if (_settings is null || _dialogs is null)
            return;
        var ok = await _dialogs.ConfirmAsync(Strings.Get("SchDeleteConfirmTitle"),
            Strings.Format("SchDeleteConfirmBody", ScheduleDescriber.Describe(schedule)), Strings.Get("SchDelete"), danger: true);
        if (!ok)
            return;
        _settings.Update(s => s with { Schedules = s.Schedules.Where(x => x.Id != schedule.Id).ToList() });
        if (Editor?.Id == schedule.Id)
            Editor = null;
        Refresh();
    }

    internal void SetEnabled(ScheduledScanSettings schedule, bool enabled)
    {
        if (_settings is null || schedule.Enabled == enabled)
            return;
        _settings.Update(s => s with
        {
            Schedules = s.Schedules.Select(x => x.Id == schedule.Id ? x with { Enabled = enabled } : x).ToList(),
        });
        Refresh();
    }

    internal async Task RunNowAsync(ScheduledScanSettings schedule)
    {
        if (_runNow is null)
            return;
        var error = await _runNow(schedule.Id);
        Message = error ?? Strings.Get("SchStarted");
        if (error is null)
            Navigate?.Invoke(typeof(ScanViewModel));
    }
}

/// <summary>Fila de la lista: descripción, tipo, acción y próximo inicio.</summary>
public partial class ScheduleRowViewModel : ViewModelBase
{
    private readonly SchedulerViewModel _owner;
    private bool _loading = true;

    public ScheduleRowViewModel(ScheduledScanSettings schedule, DateTimeOffset? next, SchedulerViewModel owner)
    {
        Schedule = schedule;
        _owner = owner;
        Description = ScheduleDescriber.Describe(schedule);
        TypeText = ScheduleEditorViewModel.TypeName(schedule.Type)
            + (schedule.Type == ScanType.Custom ? " · " + string.Join(", ", schedule.Paths) : "");
        ActionText = Strings.Get(schedule.Action == ScheduledAction.Quarantine ? "SchActionQuarantineShort" : "SchActionReportShort");
        NextText = next is null ? Strings.Get("SchNextNone") : Strings.Format("SchNext", Format.DateTime(next.Value));
        var exe = Environment.ProcessPath ?? "ClamAVSentinel";
        TaskText = OperatingSystem.IsWindows() ? Strings.Format("AdvTaskWindows", Platform.Windows.WindowsTaskXml.TaskName(schedule.Id))
            : OperatingSystem.IsMacOS() ? Strings.Format("AdvTaskMac", Platform.MacOS.LaunchAgentPlist.Label(schedule.Id))
            : "";
        CommandText = Strings.Format("AdvTaskCommand", $"\"{exe}\" {LaunchOptions.ScheduledArgument} {schedule.Id:D}");
        IsEnabled = schedule.Enabled;
        _loading = false;
    }

    public ScheduledScanSettings Schedule { get; }
    public string Description { get; }
    public string TypeText { get; }
    public string ActionText { get; }
    public string NextText { get; }

    /// <summary>Modo avanzado: nombre de la tarea del SO y comando que ejecuta.</summary>
    public string TaskText { get; }
    public string CommandText { get; }

    [ObservableProperty] private bool _isEnabled;

    partial void OnIsEnabledChanged(bool value)
    {
        if (!_loading)
            _owner.SetEnabled(Schedule, value);
    }

    [RelayCommand]
    private void Edit() => _owner.Edit(Schedule);

    [RelayCommand]
    private Task DeleteAsync() => _owner.DeleteAsync(Schedule);

    [RelayCommand]
    private Task RunNowAsync() => _owner.RunNowAsync(Schedule);
}

/// <summary>Formulario de un análisis programado (nuevo o existente).</summary>
public partial class ScheduleEditorViewModel : ViewModelBase
{
    private readonly ScheduledScanSettings _original;
    private readonly IDialogs? _dialogs;

    public ScheduleEditorViewModel(ScheduledScanSettings schedule, bool isNew, IDialogs? dialogs)
    {
        _original = schedule;
        _dialogs = dialogs;
        IsNew = isNew;
        _type = schedule.Type;
        _frequency = schedule.Frequency;
        _time = schedule.Time.ToTimeSpan();
        _dayOfWeekIndex = DayIndex(schedule.DayOfWeek);
        _dayOfMonth = schedule.DayOfMonth;
        _quarantine = schedule.Action == ScheduledAction.Quarantine;
        _enabled = schedule.Enabled;
        Paths = new ObservableCollection<string>(schedule.Paths);
        Paths.CollectionChanged += (_, _) => OnPropertyChanged(nameof(HasPaths));
    }

    public Guid Id => _original.Id;
    public bool IsNew { get; }
    public string Heading => Strings.Get(IsNew ? "SchNew" : "SchEditorEdit");

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsCustom))]
    private ScanType _type;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsWeekly), nameof(IsMonthly), nameof(Summary))]
    private ScheduleFrequency _frequency;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private TimeSpan? _time;

    /// <summary>0 = lunes … 6 = domingo (orden de la lista; la v1.0.11 confundía el domingo).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary))]
    private int _dayOfWeekIndex;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(Summary), nameof(ShowMonthHint))]
    private decimal? _dayOfMonth;

    [ObservableProperty] private bool _quarantine;
    [ObservableProperty] private bool _enabled;

    /// <summary>00 a 23 para la lista de horas.</summary>
    public IReadOnlyList<string> Hours { get; } = Enumerable.Range(0, 24).Select(h => h.ToString("00", CultureInfo.InvariantCulture)).ToList();

    /// <summary>00, 05 … 55 para la lista de minutos.</summary>
    public IReadOnlyList<string> Minutes { get; } = Enumerable.Range(0, 12).Select(m => (m * 5).ToString("00", CultureInfo.InvariantCulture)).ToList();

    /// <summary>Hora elegida en la lista (0 a 23).</summary>
    public int HourIndex
    {
        get => (Time ?? _original.Time.ToTimeSpan()).Hours;
        set
        {
            var t = Time ?? _original.Time.ToTimeSpan();
            if (value is < 0 or > 23 || value == t.Hours)
                return;
            Time = new TimeSpan(value, t.Minutes, 0);
        }
    }

    /// <summary>Posición en la lista de minutos (de 5 en 5; un minuto suelto se redondea hacia abajo).</summary>
    public int MinuteIndex
    {
        get => (Time ?? _original.Time.ToTimeSpan()).Minutes / 5;
        set
        {
            var t = Time ?? _original.Time.ToTimeSpan();
            if (value is < 0 or > 11 || value == t.Minutes / 5)
                return;
            Time = new TimeSpan(t.Hours, value * 5, 0);
        }
    }

    partial void OnTimeChanged(TimeSpan? value)
    {
        OnPropertyChanged(nameof(HourIndex));
        OnPropertyChanged(nameof(MinuteIndex));
    }
    [ObservableProperty] private string _error = "";

    public ObservableCollection<string> Paths { get; }
    public bool HasPaths => Paths.Count > 0;
    public bool IsCustom => Type == ScanType.Custom;
    public bool IsWeekly => Frequency == ScheduleFrequency.Weekly;
    public bool IsMonthly => Frequency == ScheduleFrequency.Monthly;
    public bool ShowMonthHint => IsMonthly && DayOfMonth > 28;

    /// <summary>Días de la semana de lunes a domingo en el idioma de la interfaz.</summary>
    public IReadOnlyList<string> DayNames { get; } = Enumerable.Range(0, 7)
        .Select(i => Culture.DateTimeFormat.GetDayName(DayFromIndex(i))).Select(Capitalize).ToList();

    /// <summary>"Cada viernes a las 09:30" con lo que hay en el formulario.</summary>
    public string Summary => ScheduleDescriber.Describe(ToSettings());

    private static CultureInfo Culture => Strings.Culture ?? CultureInfo.CurrentUICulture;

    public static string TypeName(ScanType type) => Strings.Get(type switch
    {
        ScanType.Quick => "TileQuickTitle",
        ScanType.Full => "TileFullTitle",
        _ => "TileCustomTitle",
    });

    [RelayCommand]
    private void SetType(ScanType type) => Type = type;

    [RelayCommand]
    private void SetFrequency(ScheduleFrequency frequency) => Frequency = frequency;

    [RelayCommand]
    private async Task AddFolderAsync()
    {
        if (_dialogs is null)
            return;
        foreach (var folder in await _dialogs.PickFoldersAsync())
        {
            if (!Paths.Contains(folder, StringComparer.OrdinalIgnoreCase))
                Paths.Add(folder);
        }
        Error = "";
    }

    [RelayCommand]
    private void RemoveFolder(string folder) => Paths.Remove(folder);

    /// <summary>Comprueba el formulario y deja el motivo en <see cref="Error"/>.</summary>
    public bool Validate()
    {
        Error = IsCustom && Paths.Count == 0 ? Strings.Get("SchNeedFolders") : "";
        return Error.Length == 0;
    }

    public ScheduledScanSettings ToSettings() => _original with
    {
        Type = Type,
        Paths = IsCustom ? Paths.ToList() : [],
        Frequency = Frequency,
        Time = TimeOnly.FromTimeSpan(Time ?? _original.Time.ToTimeSpan()),
        DayOfWeek = DayFromIndex(DayOfWeekIndex),
        DayOfMonth = (int)Math.Clamp(DayOfMonth ?? _original.DayOfMonth, 1, 31),
        Action = Quarantine ? ScheduledAction.Quarantine : ScheduledAction.ReportOnly,
        Enabled = Enabled,
    };

    public static DayOfWeek DayFromIndex(int index) => (DayOfWeek)((Math.Clamp(index, 0, 6) + 1) % 7);

    public static int DayIndex(DayOfWeek day) => ((int)day + 6) % 7;

    private static string Capitalize(string s) => s.Length == 0 ? s : char.ToUpper(s[0], Culture) + s[1..];
}
