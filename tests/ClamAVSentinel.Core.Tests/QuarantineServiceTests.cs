using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Quarantine;

namespace ClamAVSentinel.Core.Tests;

public class QuarantineServiceTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "cs-qs-" + Guid.NewGuid().ToString("N"));

    public QuarantineServiceTests() => Directory.CreateDirectory(_root);

    public void Dispose()
    {
        try { Directory.Delete(_root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    [Fact]
    public async Task EachItemOfABatchIsRecordedWithItsRealOutcome()
    {
        var history = new HistoryStore(Path.Combine(_root, "history"));
        var service = new QuarantineService(new QuarantineStore(Path.Combine(_root, "q")), history);
        var ok = Path.Combine(_root, "ok.bin");
        File.WriteAllText(ok, "marcador inofensivo");
        var missing = Path.Combine(_root, "no-existe.bin");

        var changed = 0;
        service.Changed += (_, _) => changed++;
        var result = await service.QuarantineManyAsync([(ok, "Win.Test.A"), (missing, "Win.Test.B")]);

        Assert.Single(result.Succeeded);
        Assert.Single(result.Failed);
        var entries = history.Recent(10);
        Assert.Contains(entries, e => e.Kind == HistoryKind.Quarantined && e.Status == HistoryStatus.Success
            && e.Details[HistoryDetailKeys.Path] == ok);
        Assert.Contains(entries, e => e.Kind == HistoryKind.QuarantineFailed && e.Status == HistoryStatus.Error
            && e.Details[HistoryDetailKeys.ThreatName] == "Win.Test.B" && e.Details.ContainsKey(HistoryDetailKeys.ErrorMessage));
        Assert.Equal(1, changed);
    }

    [Fact]
    public async Task RestoreAndDeleteAreRecorded()
    {
        var history = new HistoryStore(Path.Combine(_root, "history"));
        var service = new QuarantineService(new QuarantineStore(Path.Combine(_root, "q")), history);
        var a = Path.Combine(_root, "a.bin");
        var b = Path.Combine(_root, "b.bin");
        File.WriteAllText(a, "uno");
        File.WriteAllText(b, "dos");
        await service.QuarantineManyAsync([(a, "T.A"), (b, "T.B")]);
        var items = service.List();

        var restored = await service.RestoreManyAsync([items.First(i => i.OriginalPath == a).Id]);
        var deleted = service.DeleteMany([items.First(i => i.OriginalPath == b).Id]);

        Assert.True(restored.AllSucceeded);
        Assert.True(deleted.AllSucceeded);
        Assert.True(File.Exists(a));
        Assert.Empty(service.List());
        var kinds = history.Recent(10).Select(e => e.Kind).ToList();
        Assert.Contains(HistoryKind.Restored, kinds);
        Assert.Contains(HistoryKind.Deleted, kinds);
    }
}
