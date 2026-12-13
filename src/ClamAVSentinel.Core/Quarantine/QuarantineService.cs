using ClamAVSentinel.Core.History;

namespace ClamAVSentinel.Core.Quarantine;

/// <summary>
/// Cuarentena + historial: cada elemento de una operación deja su propia línea en el historial con el resultado real
/// (la versión Tauri escribía "resuelto" aunque fallaran algunos). La usan la app y el escaneo programado.
/// </summary>
public sealed class QuarantineService(QuarantineStore store, HistoryStore history)
{
    public QuarantineStore Store { get; } = store;

    /// <summary>Se dispara después de cualquier cambio en el contenido de la cuarentena (contadores de la UI).</summary>
    public event EventHandler? Changed;

    /// <summary>Rutas recién restauradas (el tiempo real las respeta un rato para no volver a aislarlas).</summary>
    public event EventHandler<IReadOnlyList<string>>? Restored;

    public IReadOnlyList<QuarantineItem> List() => Store.List();

    public async Task<BulkResult<QuarantineResult>> QuarantineManyAsync(
        IEnumerable<(string Path, string Threat)> files, Guid? logId = null, CancellationToken ct = default)
    {
        var list = files.ToList();
        var result = await Store.QuarantineManyAsync(list.Select(f => (f.Path, f.Threat)), ct).ConfigureAwait(false);
        foreach (var ok in result.Succeeded)
            Record(HistoryKind.Quarantined, HistoryStatus.Success, ok.Outcome.Item!.ThreatName, ok.Outcome.Item.OriginalPath, null, logId);
        foreach (var fail in result.Failed)
        {
            var threat = list.FirstOrDefault(f => f.Path == fail.Target).Threat ?? "";
            Record(HistoryKind.QuarantineFailed, HistoryStatus.Error, threat, fail.Target, fail.Message, logId);
        }
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public async Task<BulkResult<RestoreResult>> RestoreManyAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        var result = await Store.RestoreManyAsync(ids, ct).ConfigureAwait(false);
        foreach (var ok in result.Succeeded)
            Record(HistoryKind.Restored, ok.Outcome.Warning is null ? HistoryStatus.Success : HistoryStatus.Warning,
                ok.Outcome.Item?.ThreatName ?? "", ok.Outcome.RestoredPath ?? ok.Target, ok.Outcome.Warning, null);
        foreach (var fail in result.Failed)
            Record(HistoryKind.Restored, HistoryStatus.Error, fail.Item?.ThreatName ?? "", fail.Item?.OriginalPath ?? fail.Target, fail.Message, null);
        var restored = result.Succeeded.Select(ok => ok.Outcome.RestoredPath).OfType<string>().ToList();
        if (restored.Count > 0)
            Restored?.Invoke(this, restored);
        Changed?.Invoke(this, EventArgs.Empty);
        return result;
    }

    public BulkResult<DeleteResult> DeleteMany(IEnumerable<Guid> ids)
    {
        var result = Store.DeleteMany(ids);
        RecordDeletes(result);
        return result;
    }

    public BulkResult<DeleteResult> Clear()
    {
        var result = Store.Clear();
        RecordDeletes(result);
        return result;
    }

    private void RecordDeletes(BulkResult<DeleteResult> result)
    {
        foreach (var ok in result.Succeeded)
            Record(HistoryKind.Deleted, HistoryStatus.Success, ok.Outcome.Item?.ThreatName ?? "", ok.Outcome.Item?.OriginalPath ?? ok.Target, null, null);
        foreach (var fail in result.Failed)
            Record(HistoryKind.Deleted, HistoryStatus.Error, fail.Item?.ThreatName ?? "", fail.Item?.OriginalPath ?? fail.Target, fail.Message, null);
        Changed?.Invoke(this, EventArgs.Empty);
    }

    private void Record(HistoryKind kind, HistoryStatus status, string threat, string path, string? error, Guid? logId)
    {
        var details = new Dictionary<string, string>
        {
            [HistoryDetailKeys.ThreatName] = threat,
            [HistoryDetailKeys.Path] = path,
        };
        if (error is not null)
            details[HistoryDetailKeys.ErrorMessage] = error;
        try
        {
            history.Append(new HistoryEntry { Kind = kind, Status = status, Details = details, LogId = logId });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or TimeoutException)
        {
            // El archivo ya se movió (o se restauró): que el historial esté ocupado no puede deshacer ni tapar eso.
            System.Diagnostics.Trace.WriteLine($"Historial ({kind}): {ex.Message}");
        }
    }
}
