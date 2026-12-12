using System.Collections.ObjectModel;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using Avalonia.Threading;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>Qué muestra la tarjeta principal de la pantalla de análisis.</summary>
public enum ScanPhase { Idle, Preparing, Running, Finished }

public partial class ScanViewModel : PageViewModel
{
    private readonly ScanCoordinator? _scans;
    private readonly EngineService? _engine;
    private readonly SettingsStore? _settings;
    private readonly QuarantineService? _quarantine;
    private readonly IDialogs? _dialogs;
    private Guid? _sessionId;

    /// <summary>Solo para pruebas: fija la sesión que la pantalla está siguiendo.</summary>
    internal void FollowSession(Guid id)
    {
        _sessionId = id;
        Phase = ScanPhase.Running;
    }

    public ScanViewModel() { }

    public ScanViewModel(ScanCoordinator scans, EngineService engine, SettingsStore settings, QuarantineService quarantine, IDialogs dialogs)
    {
        _scans = scans;
        _engine = engine;
        _settings = settings;
        _quarantine = quarantine;
        _dialogs = dialogs;
        LoadOptions(settings.Current);
        // Los eventos llegan desde hilos del motor: todo se pasa al hilo de la interfaz y se filtra por sesión,
        // para que un análisis detenido no ensucie el siguiente (fallo del proyecto original).
        scans.ProgressChanged += (_, p) => Dispatcher.UIThread.Post(() => OnProgress(p));
        scans.StateChanged += (_, e) => Dispatcher.UIThread.Post(() => OnState(e));
        scans.Finished += (_, r) => Dispatcher.UIThread.Post(() => OnFinished(r));
        // Una sesión que no arrancó esta pantalla (bandeja, programador, USB) también se muestra aquí.
        scans.SessionStarted += (_, s) => Dispatcher.UIThread.Post(() =>
        {
            if (s.Id != _sessionId && s.IsActive)
                Follow(s);
        });
        settings.Changed += (_, s) => Dispatcher.UIThread.Post(() => LoadOptions(s));
    }

    public override string Title => Strings.Get("PageScanTitle");
    public override string IconKey => "radar";
    public override string NavTitle => Strings.Get("NavScan");

    // ---------- Tipo y objetivos ----------

    [ObservableProperty] private ScanType _selectedType = ScanType.Quick;
    public ObservableCollection<string> Targets { get; } = [];
    public bool IsCustom => SelectedType == ScanType.Custom;
    public bool HasTargets => Targets.Count > 0;

    partial void OnSelectedTypeChanged(ScanType value)
    {
        OnPropertyChanged(nameof(IsCustom));
        OnPropertyChanged(nameof(CommandPreview));
        StartCommand.NotifyCanExecuteChanged();
    }

    /// <summary>Deja preparada la pantalla con el tipo pedido desde otra página (null = personalizado sin objetivos).</summary>
    public void Prepare(HistoryScanType? type)
    {
        SelectedType = type switch
        {
            HistoryScanType.Quick => ScanType.Quick,
            HistoryScanType.Full => ScanType.Full,
            _ => ScanType.Custom,
        };
    }

    [RelayCommand] private void SelectType(ScanType type) => SelectedType = type;

    public void AddTargets(IEnumerable<string> paths)
    {
        foreach (var p in paths.Where(p => !string.IsNullOrWhiteSpace(p)))
        {
            if (!Targets.Contains(p, StringComparer.OrdinalIgnoreCase))
                Targets.Add(p);
        }
        SelectedType = ScanType.Custom;
        TargetsChanged();
    }

    [RelayCommand]
    private void RemoveTarget(string path)
    {
        Targets.Remove(path);
        TargetsChanged();
    }

    private void TargetsChanged()
    {
        OnPropertyChanged(nameof(HasTargets));
        OnPropertyChanged(nameof(CommandPreview));
        StartCommand.NotifyCanExecuteChanged();
    }

    [RelayCommand]
    private async Task AddFolder()
    {
        if (_dialogs is not null)
            AddTargets(await _dialogs.PickFoldersAsync());
    }

    [RelayCommand]
    private async Task AddFile()
    {
        if (_dialogs is not null)
            AddTargets(await _dialogs.PickFilesAsync());
    }

    // ---------- Opciones (son ajustes: valen para todos los análisis) ----------

    [ObservableProperty] private bool _recursive = true;
    [ObservableProperty] private bool _detectPua;
    [ObservableProperty] private bool _heuristicAlerts;
    [ObservableProperty] private bool _scanArchives;
    [ObservableProperty] private bool _autoQuarantine;
    private bool _loading;

    private void LoadOptions(AppSettings s)
    {
        _loading = true;
        DetectPua = s.DetectPua;
        HeuristicAlerts = s.HeuristicAlerts;
        ScanArchives = s.ScanArchives;
        AutoQuarantine = s.AutoQuarantine;
        _loading = false;
        OnPropertyChanged(nameof(CommandPreview));
    }

    partial void OnRecursiveChanged(bool value) => OnPropertyChanged(nameof(CommandPreview));
    partial void OnDetectPuaChanged(bool value) => Save(s => s with { DetectPua = value });
    partial void OnHeuristicAlertsChanged(bool value) => Save(s => s with { HeuristicAlerts = value });
    partial void OnScanArchivesChanged(bool value) => Save(s => s with { ScanArchives = value });
    partial void OnAutoQuarantineChanged(bool value) => Save(s => s with { AutoQuarantine = value });

    private void Save(Func<AppSettings, AppSettings> change)
    {
        if (!_loading)
            _settings?.Update(change);
        OnPropertyChanged(nameof(CommandPreview));
    }

    /// <summary>Comando clamscan con las mismas opciones (modo avanzado). Es informativo: el análisis usa clamd si puede.</summary>
    public string CommandPreview
    {
        get
        {
            var settings = (_settings?.Current ?? new AppSettings()) with
            {
                DetectPua = DetectPua, HeuristicAlerts = HeuristicAlerts, ScanArchives = ScanArchives,
            };
            var args = ClamscanFallback.BuildArguments("x", settings, _engine?.Paths.DatabaseDir)
                .Where(a => !a.StartsWith("--file-list=", StringComparison.Ordinal));
            var roots = ScanTargets.Default.Resolve(BuildRequest()).Roots;
            var exe = Path.GetFileName(_engine?.Installation?.ClamscanPath ?? "clamscan");
            return string.Join(' ', new[] { exe }.Concat(Recursive ? ["--recursive"] : []).Concat(args).Concat(roots).Select(Quote));
        }
    }

    private static string Quote(string s) => s.Contains(' ') ? $"\"{s}\"" : s;

    private ScanRequest BuildRequest() => SelectedType switch
    {
        ScanType.Quick => ScanRequest.Quick(),
        ScanType.Full => ScanRequest.Full(),
        _ => ScanRequest.Custom(Targets, Recursive),
    };

    // ---------- Ejecución ----------

    [ObservableProperty] private ScanPhase _phase = ScanPhase.Idle;
    [ObservableProperty] private bool _isPaused;
    [ObservableProperty] private string _startedText = "";
    [ObservableProperty] private string _percentText = "";
    [ObservableProperty] private string _remainingText = "";
    [ObservableProperty] private double _percent;
    [ObservableProperty] private bool _totalUnknown = true;
    [ObservableProperty] private string _currentFile = "";
    [ObservableProperty] private string _scannedText = "0";
    [ObservableProperty] private string _speedText = "";
    [ObservableProperty] private int _threats;
    [ObservableProperty] private string? _startError;

    public bool IsIdle => Phase == ScanPhase.Idle;
    public bool IsBusy => Phase is ScanPhase.Preparing or ScanPhase.Running;
    public bool IsFinished => Phase == ScanPhase.Finished;

    partial void OnPhaseChanged(ScanPhase value)
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsBusy));
        OnPropertyChanged(nameof(IsFinished));
        StartCommand.NotifyCanExecuteChanged();
        PauseCommand.NotifyCanExecuteChanged();
        StopCommand.NotifyCanExecuteChanged();
        UpdateBadge();
    }

    private bool CanStart() => !IsBusy && (SelectedType != ScanType.Custom || Targets.Count > 0);

    [RelayCommand(CanExecute = nameof(CanStart))]
    private async Task Start()
    {
        if (_scans is null || _engine is null)
            return;
        StartError = null;
        Result = null;
        Phase = ScanPhase.Preparing;
        CurrentFile = Strings.Get("SPreparing");
        // Si clamd no arranca, la sesión sigue con clamscan y lo explica en el resultado.
        await _engine.EnsureClamdAsync();
        var started = _scans.TryStart(BuildRequest());
        if (!started.Started)
        {
            StartError = started.Error;
            Phase = ScanPhase.Idle;
            return;
        }
        Follow(started.Session!);
    }

    /// <summary>Pasa a mostrar <paramref name="session"/> (la propia o una lanzada desde la bandeja, el programador o un USB).</summary>
    private void Follow(ScanSession session)
    {
        _sessionId = session.Id;
        StartError = null;
        Result = null;
        IsPaused = false;
        Threats = 0;
        ScannedText = "0";
        SpeedText = "";
        StartedText = Strings.Format("SStartedAt", Format.DateTime(DateTimeOffset.Now), session.Engine == ScanEngineKind.None ? "…" : session.Engine.ToString().ToLowerInvariant());
        Phase = ScanPhase.Running;
    }

    private bool CanControl() => Phase == ScanPhase.Running;

    [RelayCommand(CanExecute = nameof(CanControl))]
    private void Pause()
    {
        if (_scans?.Current is not { } s || s.Id != _sessionId)
            return;
        if (IsPaused ? s.Resume() : s.Pause())
            IsPaused = !IsPaused;
        UpdateBadge();
    }

    [RelayCommand(CanExecute = nameof(CanControl))]
    private void Stop()
    {
        if (_scans?.Current is { } s && s.Id == _sessionId)
            s.Cancel();
    }

    internal void OnProgress(ScanProgress p)
    {
        if (p.SessionId != _sessionId || Phase != ScanPhase.Running)
            return;
        CurrentFile = p.CurrentFile ?? "";
        ScannedText = Format.Number(p.FilesScanned);
        SpeedText = Strings.Format("SSpeedValue", Math.Round(p.FilesPerSecond));
        Threats = p.ThreatsFound;
        TotalUnknown = p.EstimatedTotal is not > 0;
        Percent = TotalUnknown ? 0 : Math.Min(100, 100.0 * p.FilesScanned / p.EstimatedTotal!.Value);
        PercentText = TotalUnknown ? Strings.Get("SCounting") : Strings.Format("SPercent", (int)Percent);
        RemainingText = p.EstimatedRemaining is { } r ? Strings.Format("SRemaining", Format.Duration(r)) : "";
        if (_scans?.Current is { } s && s.Id == _sessionId && s.Engine != ScanEngineKind.None)
            StartedText = StartedText[..(StartedText.LastIndexOf(' ') + 1)] + s.Engine.ToString().ToLowerInvariant();
        UpdateBadge();
    }

    private void OnState(ScanStateChangedEventArgs e)
    {
        if (e.SessionId != _sessionId)
            return;
        IsPaused = e.State == ScanState.Paused;
        UpdateBadge();
    }

    internal void OnFinished(ScanResult r)
    {
        if (r.Id != _sessionId)
            return;
        Result = new ScanResultViewModel(r, _quarantine);
        Phase = ScanPhase.Finished;
    }

    [ObservableProperty] private ScanResultViewModel? _result;

    partial void OnPercentChanged(double value) => UpdateBadge();
    partial void OnTotalUnknownChanged(bool value) => UpdateBadge();

    [RelayCommand]
    private void NewScan()
    {
        Result = null;
        Phase = ScanPhase.Idle;
    }

    private void UpdateBadge()
    {
        (BadgeText, BadgeKind) = Phase switch
        {
            ScanPhase.Running when IsPaused => (Strings.Get("SBadgePaused"), "warning"),
            ScanPhase.Running or ScanPhase.Preparing => (Strings.Format("SBadgeRunning", TotalUnknown ? "…" : $"{(int)Percent} %"), "info"),
            _ => (null, "info"),
        };
        PauseText = Strings.Get(IsPaused ? "SResume" : "SPause");
    }

    [ObservableProperty] private string _pauseText = Strings.Get("SPause");
}

/// <summary>Resultado de un análisis terminado, con la opción de poner en cuarentena lo detectado.</summary>
public partial class ScanResultViewModel : ObservableObject
{
    private readonly QuarantineService? _quarantine;

    public ScanResultViewModel(ScanResult r, QuarantineService? quarantine)
    {
        Result = r;
        _quarantine = quarantine;
        var done = r.Quarantine?.Succeeded.Select(s => s.Target).ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        foreach (var d in r.Detections)
            Detections.Add(new DetectionItemViewModel(d, done.Contains(d.Path), this));
        Skipped = r.SkippedFiles.Select(s => $"{s.Path} — {s.Reason}").ToList();
        Errors = r.ErrorList.Select(e => string.IsNullOrEmpty(e.Path) ? e.Message : $"{e.Path} — {e.Message}").ToList();
    }

    public ScanResult Result { get; }
    public ObservableCollection<DetectionItemViewModel> Detections { get; } = [];
    public IReadOnlyList<string> Skipped { get; }
    public IReadOnlyList<string> Errors { get; }

    public string Title => Result.State switch
    {
        ScanState.Cancelled => Strings.Get("SResultCancelled"),
        ScanState.Failed => Strings.Get("SResultFailed"),
        _ when Result.ThreatsFound > 0 => Strings.Format("SResultThreats", Result.ThreatsFound),
        _ when Result.IsClean => Strings.Get("SResultClean"),
        _ => Strings.Get("SResultIncomplete"),
    };

    public string Kind => Result.State == ScanState.Failed || Result.ThreatsFound > 0 ? "error"
        : Result.IsClean ? "success" : "warning";

    public string Summary => Strings.Format("SResultSummary", Format.Number(Result.FilesScanned),
        Format.Duration(Result.FinishedAt - Result.StartedAt), Result.Skipped, Result.Errors);

    public string? FailureText => Result.FailureMessage;
    public string? FallbackText => Result.FallbackReason is { } f ? Strings.Format("SFallback", f) : null;
    public string SkippedTitle => Strings.Format("SSkippedTitle", Result.Skipped);
    public string ErrorsTitle => Strings.Format("SErrorsTitle", Result.Errors);
    public bool HasSkipped => Skipped.Count > 0;
    public bool HasErrors => Errors.Count > 0;
    public bool HasPending => Detections.Any(d => !d.IsQuarantined);

    [ObservableProperty] private string? _quarantineMessage;

    [RelayCommand]
    private Task QuarantineAll() => QuarantineAsync(Detections.Where(d => !d.IsQuarantined).ToList());

    internal async Task QuarantineAsync(IReadOnlyList<DetectionItemViewModel> items)
    {
        if (_quarantine is null || items.Count == 0)
            return;
        var result = await _quarantine.QuarantineManyAsync(items.Select(i => (i.Detection.Path, i.Detection.Signature)), Result.LogId);
        var ok = result.Succeeded.Select(s => s.Target).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var i in items.Where(i => ok.Contains(i.Detection.Path)))
            i.IsQuarantined = true;
        // Resultado por elemento: si algo falló, se dice qué y por qué (no un "listo" general).
        QuarantineMessage = result.Failed.Count == 0
            ? Strings.Format("BulkResultAll", result.Succeeded.Count)
            : Strings.Format("BulkResultPartial", result.Succeeded.Count, items.Count, result.Failed.Count) + "\n" +
              string.Join("\n", result.Failed.Select(f => $"{f.Target} — {f.Message}"));
        OnPropertyChanged(nameof(HasPending));
    }
}

public partial class DetectionItemViewModel(ScanDetection detection, bool quarantined, ScanResultViewModel owner) : ObservableObject
{
    public ScanDetection Detection { get; } = detection;
    [ObservableProperty] private bool _isQuarantined = quarantined;

    public string SeverityText => Strings.Get("Severity" + Detection.Severity);
    public string SeverityKind => Detection.Severity == Severity.Malware ? "error" : "warning";

    [RelayCommand] private Task Quarantine() => owner.QuarantineAsync([this]);
}
