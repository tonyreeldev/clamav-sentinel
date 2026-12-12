using System.Collections.ObjectModel;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Logging;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

public sealed record FilterOption<T>(string Text, T Value)
{
    public override string ToString() => Text;
}

public enum HistoryRange { Today, Last7, Last30, All }
public enum HistoryGroup { All, Scans, Quarantine, Signatures }
public enum HistoryStatusFilter { All, Ok, Warning, Error, Cancelled }

public partial class HistoryViewModel : PageViewModel
{
    /// <summary>Carpetas de logs donde puede estar el de una operación (el historial guarda solo el id).</summary>
    private static readonly string[] LogCategories = ["scan", "update", "quarantine", "realtime"];

    private readonly HistoryStore? _history;
    private readonly string _logsDir = "";
    private readonly IDialogs? _dialogs;
    private readonly Func<DateTimeOffset> _now;

    public HistoryViewModel() => _now = () => DateTimeOffset.Now;

    public HistoryViewModel(HistoryStore history, string logsDir, IDialogs dialogs, Func<DateTimeOffset>? now = null)
    {
        _history = history;
        _logsDir = logsDir;
        _dialogs = dialogs;
        _now = now ?? (() => DateTimeOffset.Now);
        _selectedRange = Ranges[2];
        _selectedGroup = Groups[0];
        _selectedStatus = Statuses[0];
        history.Appended += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public override string Title => Strings.Get("PageHistoryTitle");
    public override string IconKey => "history";
    public override string NavTitle => Strings.Get("NavHistory");

    public override IReadOnlyList<HeaderAction> HeaderActions => [new(Strings.Get("HClear"), ClearCommand, "danger")];

    public IReadOnlyList<FilterOption<HistoryRange>> Ranges { get; } =
    [
        new(Strings.Get("HRangeToday"), HistoryRange.Today),
        new(Strings.Get("HRange7"), HistoryRange.Last7),
        new(Strings.Get("HRange30"), HistoryRange.Last30),
        new(Strings.Get("HRangeAll"), HistoryRange.All),
    ];

    public IReadOnlyList<FilterOption<HistoryGroup>> Groups { get; } =
    [
        new(Strings.Get("HTypeAll"), HistoryGroup.All),
        new(Strings.Get("HTypeScans"), HistoryGroup.Scans),
        new(Strings.Get("HTypeQuarantine"), HistoryGroup.Quarantine),
        new(Strings.Get("HTypeSignatures"), HistoryGroup.Signatures),
    ];

    public IReadOnlyList<FilterOption<HistoryStatusFilter>> Statuses { get; } =
    [
        new(Strings.Get("HStatusAll"), HistoryStatusFilter.All),
        new(Strings.Get("HStatusOk"), HistoryStatusFilter.Ok),
        new(Strings.Get("HStatusWarning"), HistoryStatusFilter.Warning),
        new(Strings.Get("HStatusError"), HistoryStatusFilter.Error),
        new(Strings.Get("HStatusCancelled"), HistoryStatusFilter.Cancelled),
    ];

    [ObservableProperty] private FilterOption<HistoryRange>? _selectedRange;
    [ObservableProperty] private FilterOption<HistoryGroup>? _selectedGroup;
    [ObservableProperty] private FilterOption<HistoryStatusFilter>? _selectedStatus;
    [ObservableProperty] private string? _corruptText;

    /// <summary>Log abierto (texto) y su título; null = panel cerrado.</summary>
    [ObservableProperty] private string? _openLogText;
    [ObservableProperty] private string _openLogTitle = "";

    public ObservableCollection<HistoryRowViewModel> Rows { get; } = [];
    public bool IsEmpty => Rows.Count == 0;

    partial void OnSelectedRangeChanged(FilterOption<HistoryRange>? value) => Refresh();
    partial void OnSelectedGroupChanged(FilterOption<HistoryGroup>? value) => Refresh();
    partial void OnSelectedStatusChanged(FilterOption<HistoryStatusFilter>? value) => Refresh();

    internal static DateTimeOffset? RangeStart(HistoryRange range, DateTimeOffset now) => range switch
    {
        HistoryRange.Today => new DateTimeOffset(now.Date, now.Offset),
        HistoryRange.Last7 => now.AddDays(-7),
        HistoryRange.Last30 => now.AddDays(-30),
        _ => null,
    };

    internal static HistoryKind[]? KindsFor(HistoryGroup group) => group switch
    {
        HistoryGroup.Scans => [HistoryKind.ScanStarted, HistoryKind.ScanFinished, HistoryKind.ScheduledScan, HistoryKind.RealtimeDetection, HistoryKind.RealtimeSummary],
        HistoryGroup.Quarantine => [HistoryKind.Quarantined, HistoryKind.QuarantineFailed, HistoryKind.Restored, HistoryKind.Deleted],
        HistoryGroup.Signatures => [HistoryKind.SignatureUpdate, HistoryKind.SignatureUpdateFailed],
        _ => null,
    };

    internal static HistoryStatus[]? StatusesFor(HistoryStatusFilter filter) => filter switch
    {
        HistoryStatusFilter.Ok => [HistoryStatus.Success],
        HistoryStatusFilter.Warning => [HistoryStatus.Warning],
        HistoryStatusFilter.Error => [HistoryStatus.Error],
        HistoryStatusFilter.Cancelled => [HistoryStatus.Cancelled],
        _ => null,
    };

    public void Refresh()
    {
        if (_history is null)
            return;
        var result = _history.Query(
            from: RangeStart(SelectedRange?.Value ?? HistoryRange.All, _now()),
            kinds: KindsFor(SelectedGroup?.Value ?? HistoryGroup.All),
            statuses: StatusesFor(SelectedStatus?.Value ?? HistoryStatusFilter.All),
            limit: 1000);
        Rows.Clear();
        foreach (var e in result.Entries)
            Rows.Add(new HistoryRowViewModel(e, this));
        CorruptText = result.CorruptLines > 0 ? Strings.Format("HCorrupt", result.CorruptLines) : null;
        OnPropertyChanged(nameof(IsEmpty));
    }

    internal void OpenLog(HistoryRowViewModel row)
    {
        if (row.Entry.LogId is not { } id)
            return;
        var text = LogCategories
            .Select(c => OperationLog.Read(_logsDir, c, id.ToString("D")))
            .FirstOrDefault(t => t is not null);
        OpenLogTitle = $"{row.Operation} · {row.Date}";
        OpenLogText = text ?? Strings.Get("HLogMissing");
    }

    [RelayCommand] private void CloseLog() => OpenLogText = null;

    [RelayCommand]
    private async Task Clear()
    {
        if (_history is null || _dialogs is null)
            return;
        var range = SelectedRange ?? Ranges[^1];
        if (!await _dialogs.ConfirmAsync(Strings.Get("ConfirmClearTitle"), Strings.Format("ConfirmClearRange", range.Text), Strings.Get("Delete"), danger: true))
            return;
        var now = _now();
        if (RangeStart(range.Value, now) is { } from)
            _history.DeleteRange(from, now);
        else
            _history.DeleteBefore(now.AddSeconds(1));
        Refresh();
    }
}

public partial class HistoryRowViewModel(HistoryEntry entry, HistoryViewModel? owner) : ObservableObject
{
    public HistoryEntry Entry { get; } = entry;
    public string Date => Format.DateTime(Entry.Timestamp);
    public string Operation => Strings.Get("Kind" + Entry.Kind);
    public bool HasLog => owner is not null && Entry.LogId is not null;

    public string Detail
    {
        get
        {
            var scanType = Entry.ScanType switch
            {
                HistoryScanType.Quick => Strings.ScanTypeQuick,
                HistoryScanType.Full => Strings.ScanTypeFull,
                HistoryScanType.Custom => Strings.ScanTypeCustom,
                _ => null,
            };
            if (Entry.FilesScanned is not null)
            {
                var summary = Strings.Format("HScanSummary", Format.Number(Entry.FilesScanned ?? 0), Entry.ThreatsFound ?? 0, Entry.Skipped ?? 0, Entry.Errors ?? 0);
                return scanType is null ? summary : $"{scanType} · {summary}";
            }
            var threat = Entry.Details.GetValueOrDefault(HistoryDetailKeys.ThreatName);
            var path = Entry.Details.GetValueOrDefault(HistoryDetailKeys.Path);
            var error = Entry.Details.GetValueOrDefault(HistoryDetailKeys.ErrorMessage);
            var parts = new[] { scanType, threat, path, error }.Where(p => !string.IsNullOrEmpty(p));
            return string.Join(" · ", parts);
        }
    }

    public string StatusText => Entry.Status switch
    {
        HistoryStatus.Success => Strings.Get("HStatusOk"),
        HistoryStatus.Warning => Strings.Get("HStatusWarning"),
        HistoryStatus.Error => Strings.Get("HStatusError"),
        _ => Strings.Get("HStatusCancelled"),
    };

    public string StatusKind => Entry.Status switch
    {
        HistoryStatus.Success => "success",
        HistoryStatus.Error => "error",
        HistoryStatus.Warning => "warning",
        _ => "info",
    };

    [RelayCommand] private void ViewLog() => owner?.OpenLog(this);
}
