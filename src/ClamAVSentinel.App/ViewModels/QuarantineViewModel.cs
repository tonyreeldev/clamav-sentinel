using System.Collections.ObjectModel;
using System.Globalization;
using System.Text;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Quarantine;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

public partial class QuarantineViewModel : PageViewModel
{
    private readonly QuarantineService? _service;
    private readonly HistoryStore? _history;
    private readonly IDialogs? _dialogs;
    private List<QuarantineRowViewModel> _all = [];

    /// <summary>Sin servicios: solo para el diseñador y las capturas.</summary>
    public QuarantineViewModel() { }

    public QuarantineViewModel(QuarantineService service, HistoryStore history, IDialogs dialogs)
    {
        _service = service;
        _history = history;
        _dialogs = dialogs;
        StorePath = service.Store.Directory;
        service.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(Refresh);
        history.Appended += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(RefreshLog);
        Refresh();
        RefreshLog();
    }

    public override string Title => Strings.Get("PageQuarantineTitle");
    public override string IconKey => "inventory_2";
    public override string NavTitle => Strings.Get("NavQuarantine");

    public override IReadOnlyList<HeaderAction> HeaderActions =>
    [
        new(Strings.Get("QExport"), ExportCommand),
        new(Strings.Get("QEmpty"), EmptyCommand, "danger"),
    ];

    public ObservableCollection<QuarantineRowViewModel> Items { get; } = [];
    public ObservableCollection<DetectionRowViewModel> Detections { get; } = [];

    [ObservableProperty] private string _storePath = "";
    [ObservableProperty] private bool _showLog;
    [ObservableProperty] private string _searchText = "";
    [ObservableProperty] private bool _busy;

    /// <summary>Resultado de la última operación: resumen + una línea por cada elemento que falló.</summary>
    [ObservableProperty] private string? _resultText;
    [ObservableProperty] private string _resultKind = "success";
    public ObservableCollection<string> ResultFailures { get; } = [];

    public string FilesTabText => Strings.Format("QTabFiles", _all.Count);
    public string LogTabText => Strings.Format("QTabLog", Detections.Count);
    public bool HasItems => Items.Count > 0;
    public bool IsEmpty => _all.Count == 0;
    public bool HasFiles => _all.Count > 0;
    public bool HasSelection => _all.Any(i => i.IsSelected);
    public bool HasDetections => Detections.Count > 0;

    partial void OnSearchTextChanged(string value) => ApplyFilter();

    public void Refresh()
    {
        if (_service is null)
            return;
        var selected = _all.Where(r => r.IsSelected).Select(r => r.Item.Id).ToHashSet();
        _all = _service.List().Select(i => new QuarantineRowViewModel(i, this) { IsSelected = selected.Contains(i.Id) }).ToList();
        ApplyFilter();
        NavCount = _all.Count;
        BadgeText = _all.Count == 0 ? null : Strings.Format("QBadge", _all.Count, Format.Size(_all.Sum(i => i.Item.Size)));
        BadgeKind = "error";
        OnPropertyChanged(nameof(FilesTabText));
        OnPropertyChanged(nameof(IsEmpty));
        ExportCommand.NotifyCanExecuteChanged();
        EmptyCommand.NotifyCanExecuteChanged();
        OnSelectionChanged();
    }

    private void RefreshLog()
    {
        if (_history is null)
            return;
        var kinds = new[] { HistoryKind.Quarantined, HistoryKind.QuarantineFailed, HistoryKind.Restored, HistoryKind.Deleted, HistoryKind.RealtimeDetection };
        Detections.Clear();
        foreach (var e in _history.Query(kinds: kinds, limit: 500).Entries)
            Detections.Add(new DetectionRowViewModel(e));
        OnPropertyChanged(nameof(LogTabText));
        OnPropertyChanged(nameof(HasDetections));
    }

    private void ApplyFilter()
    {
        var q = SearchText.Trim();
        Items.Clear();
        foreach (var row in _all.Where(r => q.Length == 0
                     || r.Item.ThreatName.Contains(q, StringComparison.OrdinalIgnoreCase)
                     || r.Item.OriginalPath.Contains(q, StringComparison.OrdinalIgnoreCase)))
            Items.Add(row);
        OnPropertyChanged(nameof(HasItems));
    }

    internal void OnSelectionChanged()
    {
        OnPropertyChanged(nameof(HasSelection));
        RestoreSelectedCommand.NotifyCanExecuteChanged();
        DeleteSelectedCommand.NotifyCanExecuteChanged();
    }

    [ObservableProperty] private bool _allSelected;

    partial void OnAllSelectedChanged(bool value)
    {
        foreach (var row in Items)
            row.IsSelected = value;
    }

    [RelayCommand] private void ShowFiles() => ShowLog = false;
    [RelayCommand] private void ShowDetections() => ShowLog = true;

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private Task RestoreSelected() => RestoreAsync(_all.Where(r => r.IsSelected).Select(r => r.Item.Id).ToList());

    internal Task RestoreOne(QuarantineItem item) => RestoreAsync([item.Id]);

    private async Task RestoreAsync(IReadOnlyList<Guid> ids)
    {
        if (_service is null || ids.Count == 0)
            return;
        Busy = true;
        try
        {
            var result = await _service.RestoreManyAsync(ids);
            ShowResult(result.Succeeded.Count, result.Total, result.Failed);
        }
        finally
        {
            Busy = false;
        }
    }

    [RelayCommand(CanExecute = nameof(HasSelection))]
    private async Task DeleteSelected()
    {
        if (_service is null || _dialogs is null)
            return;
        var ids = _all.Where(r => r.IsSelected).Select(r => r.Item.Id).ToList();
        if (!await _dialogs.ConfirmAsync(Strings.Get("ConfirmDeleteTitle"), Strings.Format("ConfirmDeleteBody", ids.Count), Strings.Get("Delete"), danger: true))
            return;
        var result = _service.DeleteMany(ids);
        ShowResult(result.Succeeded.Count, result.Total, result.Failed);
    }

    [RelayCommand(CanExecute = nameof(HasFiles))]
    private async Task Empty()
    {
        if (_service is null || _dialogs is null || _all.Count == 0)
            return;
        if (!await _dialogs.ConfirmAsync(Strings.Get("ConfirmEmptyTitle"), Strings.Format("ConfirmEmptyBody", _all.Count), Strings.Get("Delete"), danger: true))
            return;
        var result = _service.Clear();
        ShowResult(result.Succeeded.Count, result.Total, result.Failed);
    }

    [RelayCommand(CanExecute = nameof(HasFiles))]
    private async Task Export()
    {
        if (_dialogs is null)
            return;
        var path = await _dialogs.SaveFileAsync($"cuarentena-{DateTime.Now:yyyyMMdd-HHmm}.csv", "CSV", "csv");
        if (path is null)
            return;
        var sb = new StringBuilder();
        sb.AppendLine("signature;severity;original_path;sha256;size_bytes;quarantined_at");
        foreach (var r in _all)
            sb.AppendLine(string.Join(';', Csv(r.Item.ThreatName), r.Item.Severity, Csv(r.Item.OriginalPath), r.Item.Sha256,
                r.Item.Size.ToString(CultureInfo.InvariantCulture), r.Item.QuarantinedAt.ToString("o", CultureInfo.InvariantCulture)));
        ResultFailures.Clear();
        try
        {
            await File.WriteAllTextAsync(path, sb.ToString(), new UTF8Encoding(true));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Abierto en Excel, de solo lectura o disco lleno: se avisa, sin tumbar la app.
            ResultKind = "error";
            ResultText = Strings.Format("ExportFailed", ex.Message);
            return;
        }
        ResultKind = "success";
        ResultText = Strings.Format("ExportSaved", path);
    }

    [RelayCommand] private void DismissResult() => ResultText = null;

    /// <summary>
    /// Campo CSV entre comillas. Si empieza con =, +, -, @, tabulador o retorno se antepone un apóstrofo: Excel ejecuta
    /// como fórmula aunque esté entre comillas, y el nombre de un archivo malicioso podría aprovecharlo.
    /// </summary>
    internal static string Csv(string value)
    {
        if (value.Length > 0 && value[0] is '=' or '+' or '-' or '@' or '\t' or '\r')
            value = "'" + value;
        return $"\"{value.Replace("\"", "\"\"")}\"";
    }

    private void ShowResult(int ok, int total, IReadOnlyList<BulkFailure> failed)
    {
        ResultFailures.Clear();
        foreach (var f in failed)
            ResultFailures.Add($"{f.Item?.OriginalPath ?? f.Target}: {f.Message}");
        ResultKind = failed.Count == 0 ? "success" : ok == 0 ? "error" : "warning";
        ResultText = failed.Count == 0
            ? Strings.Format("BulkResultAll", total)
            : Strings.Format("BulkResultPartial", ok, total, failed.Count);
        AllSelected = false;
        Refresh();
    }
}

public partial class QuarantineRowViewModel(QuarantineItem item, QuarantineViewModel owner) : ObservableObject
{
    public QuarantineItem Item { get; } = item;

    [ObservableProperty] private bool _isSelected;

    partial void OnIsSelectedChanged(bool value) => owner.OnSelectionChanged();

    public string ShortHashLine => $"SHA256: {Format.ShortHash(Item.Sha256)} · {Format.Size(Item.Size)}";
    public string Date => Format.DateTime(Item.QuarantinedAt);

    public string SeverityText => Item.Severity switch
    {
        Severity.Malware => Strings.Get("SeverityMalware"),
        Severity.Pua => Strings.Get("SeverityPua"),
        Severity.Heuristic => Strings.Get("SeverityHeuristic"),
        _ => Strings.Get("SeverityUnknown"),
    };

    public string SeverityKind => Item.Severity == Severity.Malware ? "error" : "warning";

    [RelayCommand] private Task Restore() => owner.RestoreOne(Item);
}

public sealed class DetectionRowViewModel(HistoryEntry entry)
{
    public string Date { get; } = Format.DateTime(entry.Timestamp);
    public string Threat { get; } = entry.Details.GetValueOrDefault(HistoryDetailKeys.ThreatName, "");
    public string Path { get; } = entry.Details.GetValueOrDefault(HistoryDetailKeys.Path, "");
    public string? Error { get; } = entry.Details.GetValueOrDefault(HistoryDetailKeys.ErrorMessage);

    public string StatusText { get; } = entry.Kind switch
    {
        HistoryKind.Quarantined => Strings.Get("DetectionQuarantined"),
        HistoryKind.QuarantineFailed => Strings.Get("DetectionQuarantineFailed"),
        HistoryKind.Restored => Strings.Get("DetectionRestored"),
        HistoryKind.Deleted => Strings.Get("DetectionDeleted"),
        _ => Strings.Get("DetectionRealtime"),
    };

    public string StatusKind { get; } = entry.Status switch
    {
        HistoryStatus.Error => "error",
        HistoryStatus.Warning => "warning",
        _ => entry.Kind == HistoryKind.RealtimeDetection ? "warning" : "success",
    };
}
