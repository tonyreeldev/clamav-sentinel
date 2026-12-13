using System.Collections.ObjectModel;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Engine.Signatures;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Quarantine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>Qué tiene que ver primero el usuario en el panel (de lo más grave a lo normal).</summary>
public enum DashboardCondition { EngineMissing, NoSignatures, OldSignatures, EngineError, Ready }

public partial class DashboardViewModel : PageViewModel
{
    /// <summary>Firmas con más días que esto se avisan como desactualizadas (daily sale varias veces al día).</summary>
    public const int MaxSignatureAgeDays = 3;

    private readonly EngineService? _engine;
    private readonly HistoryStore? _history;
    private readonly QuarantineService? _quarantine;
    private readonly Action<HistoryScanType?>? _startScan;
    private readonly Func<DateTimeOffset> _now = () => DateTimeOffset.Now;

    public DashboardViewModel() { }

    public DashboardViewModel(EngineService engine, HistoryStore history, QuarantineService quarantine, Action<HistoryScanType?> startScan)
    {
        _engine = engine;
        _history = history;
        _quarantine = quarantine;
        _startScan = startScan;
        engine.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        history.Appended += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        quarantine.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    /// <summary>Tarjeta "Protección" (null en el diseñador).</summary>
    public ProtectionCardViewModel? Protection { get; init; }

    public bool HasProtection => Protection is not null;

    public override string Title => Strings.Get("PageDashboardTitle");
    public override string IconKey => "dashboard";
    public override string NavTitle => Strings.Get("NavDashboard");

    [ObservableProperty] private DashboardCondition _condition = DashboardCondition.Ready;
    [ObservableProperty] private string _statusTitle = "";
    [ObservableProperty] private string _statusBody = "";
    /// <summary>success / warning / error: color del ícono de estado.</summary>
    [ObservableProperty] private string _statusKind = "success";

    [ObservableProperty] private string _signatureBadge = "";
    [ObservableProperty] private string _signatureBadgeKind = "success";
    [ObservableProperty] private string _signaturePublished = "";
    [ObservableProperty] private string _updateMessage = "";
    [ObservableProperty] private bool _isUpdating;

    [ObservableProperty] private string _quarantineText = "";
    [ObservableProperty] private int _quarantineCount;

    public ObservableCollection<SignatureRow> SignatureRows { get; } = [];

    /// <summary>Modo avanzado: firmas, fecha y nivel funcional de cada base.</summary>
    public ObservableCollection<SignatureRow> SignatureDetails { get; } = [];

    [ObservableProperty] private string _signatureFolder = "";
    public ObservableCollection<HistoryRowViewModel> Recent { get; } = [];

    public bool ShowRetryLocate => Condition == DashboardCondition.EngineMissing;
    public bool ShowDownload => Condition == DashboardCondition.NoSignatures && !IsUpdating;
    public bool CanScan => Condition != DashboardCondition.EngineMissing && Condition != DashboardCondition.NoSignatures;
    public bool HasRecent => Recent.Count > 0;
    public string StatusIcon => StatusKind switch { "error" => "gpp_bad", "warning" => "gpp_maybe", _ => "verified_user" };

    partial void OnStatusKindChanged(string value) => OnPropertyChanged(nameof(StatusIcon));

    partial void OnConditionChanged(DashboardCondition value)
    {
        OnPropertyChanged(nameof(ShowRetryLocate));
        OnPropertyChanged(nameof(ShowDownload));
        OnPropertyChanged(nameof(CanScan));
        QuickScanCommand.NotifyCanExecuteChanged();
        PickScanCommand.NotifyCanExecuteChanged();
        StartTypeCommand.NotifyCanExecuteChanged();
    }

    partial void OnIsUpdatingChanged(bool value)
    {
        UpdateSignaturesCommand.NotifyCanExecuteChanged();
        OnPropertyChanged(nameof(ShowDownload));
        Refresh();
    }

    /// <summary>
    /// Primera vez (o firmas borradas): las descarga sin esperar a que el usuario pulse el botón, porque sin firmas la
    /// app no detecta nada. No hace nada si ya hay firmas, falta ClamAV o ya hay una descarga en curso.
    /// </summary>
    public Task EnsureSignaturesAsync() =>
        Condition == DashboardCondition.NoSignatures && CanUpdate() ? UpdateSignatures() : Task.CompletedTask;

    /// <summary>Estado a mostrar según el motor y las firmas. Público para probarlo sin interfaz.</summary>
    public static DashboardCondition Evaluate(bool installed, SignatureInfo signatures, bool engineError, DateTimeOffset now, out int ageDays)
    {
        ageDays = SignatureAgeDays(signatures, now);
        if (!installed)
            return DashboardCondition.EngineMissing;
        if (!signatures.HasSignatures)
            return DashboardCondition.NoSignatures;
        if (ageDays > MaxSignatureAgeDays)
            return DashboardCondition.OldSignatures;
        return engineError ? DashboardCondition.EngineError : DashboardCondition.Ready;
    }

    /// <summary>Días desde la base más reciente (daily normalmente); 0 si no hay fecha.</summary>
    public static int SignatureAgeDays(SignatureInfo signatures, DateTimeOffset now)
    {
        var newest = signatures.Databases.Select(d => d.BuildDate).Where(d => d is not null).Max();
        return newest is null ? 0 : Math.Max(0, (int)(now - newest.Value).TotalDays);
    }

    public void Refresh()
    {
        if (_engine is null || _history is null || _quarantine is null)
            return;
        var signatures = _engine.Signatures;
        Condition = Evaluate(_engine.Installation is not null, signatures, _engine.State == EngineState.Error, _now(), out var age);

        var lastScan = _history.Query(kinds: [HistoryKind.ScanFinished, HistoryKind.ScheduledScan], limit: 1).Entries.FirstOrDefault();
        var lastText = lastScan is null
            ? Strings.Get("DashNoScanYet")
            : Strings.Format("DashLastScan", Format.DateTime(lastScan.Timestamp), lastScan switch
            {
                { ThreatsFound: > 0 } => Strings.Format("DashResultThreats", lastScan.ThreatsFound!),
                { Status: HistoryStatus.Success } => Strings.Get("DashResultClean"),
                _ => Strings.Get("DashResultIncomplete"),
            });

        (StatusTitle, StatusBody, StatusKind) = Condition switch
        {
            DashboardCondition.EngineMissing => (Strings.Get("DashMissingTitle"),
                Strings.Get(OperatingSystem.IsMacOS() ? "DashMissingBodyMac" : "DashMissingBodyWindows"), "error"),
            DashboardCondition.NoSignatures when IsUpdating => (Strings.Get("DashDownloadingTitle"), Strings.Get("DashDownloadingBody"), "warning"),
            DashboardCondition.NoSignatures => (Strings.Get("DashNoSigsTitle"), Strings.Get("DashNoSigsBody"), "error"),
            DashboardCondition.OldSignatures => (Strings.Format("DashOldSigsTitle", age), Strings.Get("DashOldSigsBody") + " " + lastText, "warning"),
            DashboardCondition.EngineError => (Strings.Get("DashEngineErrorTitle"), Strings.Format("DashEngineErrorBody", _engine.StateDetail ?? ""), "warning"),
            _ => (Strings.Get("DashReadyTitle"), lastText, "success"),
        };
        BadgeText = Strings.Get(Condition switch
        {
            DashboardCondition.Ready => "BadgeReady",
            DashboardCondition.EngineMissing => "BadgeNoEngine",
            _ => "BadgeAttention",
        });
        BadgeKind = StatusKind;

        SignatureRows.Clear();
        foreach (var db in signatures.Databases)
            SignatureRows.Add(new SignatureRow(Path.GetFileName(db.FilePath), Strings.Format("SignatureFileVersion", db.Version)));
        SignatureDetails.Clear();
        foreach (var db in signatures.Databases)
            SignatureDetails.Add(new SignatureRow(Path.GetFileName(db.FilePath), Strings.Format("AdvSigDetail",
                Format.Number(db.SignatureCount), db.BuildDate is { } d ? Format.DateTime(d) : "—", db.FunctionalityLevel)));
        SignatureFolder = Strings.Format("AdvSigFolder", _engine.Paths.DatabaseDir);
        if (signatures.HasSignatures)
            SignatureRows.Add(new SignatureRow(Strings.Get("SigTotal"), Format.Number(signatures.Databases.Sum(d => d.SignatureCount))));
        var newest = signatures.Databases.Select(d => d.BuildDate).Where(d => d is not null).Max();
        SignaturePublished = newest is null ? "" : Strings.Format("SigPublished", Format.DateTime(newest.Value));
        (SignatureBadge, SignatureBadgeKind) = !signatures.HasSignatures ? (Strings.Get("SigMissing"), "error")
            : age > MaxSignatureAgeDays ? (Strings.Get("SigOld"), "warning")
            : (Strings.Get("SigFresh"), "success");

        var items = _quarantine.List();
        QuarantineCount = items.Count;
        QuarantineText = items.Count == 0 ? Strings.Get("QCardEmpty")
            : Strings.Format("QCardBody", items.Count, Format.Size(items.Sum(i => i.Size)));

        Recent.Clear();
        foreach (var e in _history.Recent(5))
            Recent.Add(new HistoryRowViewModel(e, null));
        OnPropertyChanged(nameof(HasRecent));
    }

    [RelayCommand(CanExecute = nameof(CanScan))] private void QuickScan() => _startScan?.Invoke(HistoryScanType.Quick);
    [RelayCommand(CanExecute = nameof(CanScan))] private void PickScan() => _startScan?.Invoke(HistoryScanType.Custom);
    [RelayCommand(CanExecute = nameof(CanScan))] private void StartType(HistoryScanType type) => _startScan?.Invoke(type);

    [RelayCommand] private void ReviewQuarantine() => Navigate?.Invoke(typeof(QuarantineViewModel));
    [RelayCommand] private void ViewHistory() => Navigate?.Invoke(typeof(HistoryViewModel));

    [RelayCommand]
    private void RetryLocate() => _engine?.Refresh();

    private bool CanUpdate() => !IsUpdating && _engine?.Installation?.FreshclamPath is not null;

    [RelayCommand(CanExecute = nameof(CanUpdate))]
    private Task UpdateSignatures() => RunUpdateAsync();

    /// <summary>true si se puede lanzar una actualización ahora (para la automática).</summary>
    public bool CanRunUpdate => CanUpdate();

    /// <summary>Actualiza mostrando el progreso en la tarjeta de firmas (botón y actualización automática).</summary>
    public async Task<UpdateResult?> RunUpdateAsync()
    {
        if (_engine is null || IsUpdating)
            return null;
        UpdateResult? result = null;
        IsUpdating = true;
        UpdateMessage = Strings.Get("SigUpdating");
        try
        {
            result = await _engine.UpdateSignaturesAsync(line =>
                Avalonia.Threading.Dispatcher.UIThread.Post(() => UpdateMessage = line.Trim()));
            UpdateMessage = result switch
            {
                UpdateResult.Updated => Strings.Get("SigUpdated"),
                UpdateResult.UpToDate => Strings.Get("SigUpToDate"),
                UpdateResult.Failed f => Strings.Format("SigUpdateFailed", f.Reason),
                _ => "",
            };
        }
        finally
        {
            IsUpdating = false;
        }
        return result;
    }

    /// <summary>Actualización de la app (aviso arriba del panel); null en pruebas.</summary>
    public AppUpdateViewModel? AppUpdate { get; init; }
}

public sealed record SignatureRow(string Name, string Value);
