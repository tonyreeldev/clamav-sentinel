using ClamAVSentinel.Core.History;

namespace ClamAVSentinel.Core.Tests;

public sealed class HistoryStoreTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "clamav-sentinel-tests", "history-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    private static HistoryEntry Entry(DateTimeOffset ts, HistoryKind kind = HistoryKind.ScanFinished,
        HistoryStatus status = HistoryStatus.Success) =>
        new() { Timestamp = ts, Kind = kind, Status = status };

    private static DateTimeOffset Utc(int y, int m, int d, int h = 12) => new(y, m, d, h, 0, 0, TimeSpan.Zero);

    [Fact]
    public void AppendAndReadBackRoundTrips()
    {
        var store = new HistoryStore(_dir);
        var logId = Guid.NewGuid();
        var entry = new HistoryEntry
        {
            Timestamp = new DateTimeOffset(2026, 12, 12, 10, 0, 0, TimeSpan.FromHours(-5)),
            Kind = HistoryKind.Quarantined,
            Status = HistoryStatus.Warning,
            ScanType = HistoryScanType.Custom,
            FilesScanned = 10,
            ThreatsFound = 1,
            Skipped = 2,
            Errors = 0,
            Details = { [HistoryDetailKeys.ThreatName] = "Eicar-Test-Signature", [HistoryDetailKeys.Path] = @"C:\x\eicar.com" },
            LogId = logId,
        };

        var stored = store.Append(entry);
        Assert.Equal(TimeSpan.Zero, stored.Timestamp.Offset);
        Assert.True(File.Exists(Path.Combine(_dir, "history-2026-12.jsonl")));

        var read = Assert.Single(store.Recent(10));
        Assert.Equal(entry.Id, read.Id);
        Assert.Equal(entry.Timestamp, read.Timestamp);
        Assert.Equal(HistoryKind.Quarantined, read.Kind);
        Assert.Equal(HistoryStatus.Warning, read.Status);
        Assert.Equal(HistoryScanType.Custom, read.ScanType);
        Assert.Equal(10, read.FilesScanned);
        Assert.Equal(2, read.Skipped);
        Assert.Equal("Eicar-Test-Signature", read.Details[HistoryDetailKeys.ThreatName]);
        Assert.Equal(logId, read.LogId);
    }

    [Fact]
    public void EmptyOrMissingDirectoryReturnsNothing()
    {
        var store = new HistoryStore(_dir);
        Assert.Empty(store.Recent(5));
        Assert.Equal(0, store.DeleteBefore(DateTimeOffset.UtcNow));
    }

    [Fact]
    public void OneFilePerMonthAndNewestFirst()
    {
        var store = new HistoryStore(_dir);
        store.Append(Entry(Utc(2026, 10, 5)));
        store.Append(Entry(Utc(2026, 12, 1)));
        store.Append(Entry(Utc(2026, 11, 20)));
        store.Append(Entry(Utc(2026, 12, 10)));

        Assert.Equal(3, Directory.GetFiles(_dir, "history-*.jsonl").Length);
        var all = store.Query().Entries.Select(e => e.Timestamp).ToList();
        Assert.Equal([Utc(2026, 12, 10), Utc(2026, 12, 1), Utc(2026, 11, 20), Utc(2026, 10, 5)], all);

        Assert.Equal([Utc(2026, 12, 10), Utc(2026, 12, 1)], store.Recent(2).Select(e => e.Timestamp));
        Assert.Empty(store.Recent(0));
    }

    [Fact]
    public void FiltersByDateKindAndStatus()
    {
        var store = new HistoryStore(_dir);
        store.Append(Entry(Utc(2026, 11, 1), HistoryKind.ScanFinished, HistoryStatus.Success));
        store.Append(Entry(Utc(2026, 11, 15), HistoryKind.Quarantined, HistoryStatus.Success));
        store.Append(Entry(Utc(2026, 12, 2), HistoryKind.ScanFinished, HistoryStatus.Cancelled));
        store.Append(Entry(Utc(2026, 12, 3), HistoryKind.SignatureUpdateFailed, HistoryStatus.Error));

        var range = store.Query(from: Utc(2026, 11, 10), to: Utc(2026, 12, 2));
        Assert.Equal([Utc(2026, 12, 2), Utc(2026, 11, 15)], range.Entries.Select(e => e.Timestamp));

        var scans = store.Query(kinds: [HistoryKind.ScanFinished]);
        Assert.Equal(2, scans.Entries.Count);

        var problems = store.Query(statuses: [HistoryStatus.Error, HistoryStatus.Cancelled]);
        Assert.Equal([HistoryKind.SignatureUpdateFailed, HistoryKind.ScanFinished], problems.Entries.Select(e => e.Kind));

        var combined = store.Query(from: Utc(2026, 12, 1), kinds: [HistoryKind.ScanFinished], statuses: [HistoryStatus.Cancelled], limit: 5);
        Assert.Equal(Utc(2026, 12, 2), Assert.Single(combined.Entries).Timestamp);
    }

    [Fact]
    public void DeleteRangeRemovesOnlyThatRangeAcrossMonths()
    {
        var store = new HistoryStore(_dir);
        store.Append(Entry(Utc(2026, 10, 30)));
        store.Append(Entry(Utc(2026, 11, 1)));
        store.Append(Entry(Utc(2026, 11, 30)));
        store.Append(Entry(Utc(2026, 12, 1)));
        store.Append(Entry(Utc(2026, 12, 2)));

        var deleted = store.DeleteRange(Utc(2026, 11, 1), Utc(2026, 12, 1));
        Assert.Equal(3, deleted);
        Assert.Equal([Utc(2026, 12, 2), Utc(2026, 10, 30)], store.Query().Entries.Select(e => e.Timestamp));
        // El mes que quedó vacío se borra; no quedan temporales.
        Assert.False(File.Exists(Path.Combine(_dir, "history-2026-11.jsonl")));
        Assert.Empty(Directory.GetFiles(_dir, "*.tmp"));
    }

    [Fact]
    public void DeleteBeforeIsExclusive()
    {
        var store = new HistoryStore(_dir);
        store.Append(Entry(Utc(2026, 9, 1)));
        store.Append(Entry(Utc(2026, 12, 1, 0)));
        store.Append(Entry(Utc(2026, 12, 5)));

        Assert.Equal(1, store.DeleteBefore(Utc(2026, 12, 1, 0)));
        Assert.Equal([Utc(2026, 12, 5), Utc(2026, 12, 1, 0)], store.Query().Entries.Select(e => e.Timestamp));
    }

    [Fact]
    public void DeleteRangeRejectsInvertedRange() =>
        Assert.Throws<ArgumentException>(() => new HistoryStore(_dir).DeleteRange(Utc(2026, 12, 2), Utc(2026, 12, 1)));

    [Fact]
    public void CorruptLinesAreSkippedAndCounted()
    {
        var store = new HistoryStore(_dir);
        store.Append(Entry(Utc(2026, 12, 1)));
        var file = Path.Combine(_dir, "history-2026-12.jsonl");
        File.AppendAllText(file, "{esto no es json\nnull\n{\"kind\":\"KindDelFuturoDesconocido\"}\n");
        store.Append(Entry(Utc(2026, 12, 2)));

        var result = store.Query();
        Assert.Equal(2, result.Entries.Count);
        Assert.Equal(3, result.CorruptLines);

        // Al borrar, las líneas ilegibles se conservan.
        Assert.Equal(1, store.DeleteRange(Utc(2026, 12, 1, 0), Utc(2026, 12, 1, 23)));
        result = store.Query();
        Assert.Single(result.Entries);
        Assert.Equal(3, result.CorruptLines);
    }

    [Fact]
    public void AppendedEventIsRaised()
    {
        var store = new HistoryStore(_dir);
        HistoryEntry? received = null;
        store.Appended += (_, e) => received = e;
        var stored = store.Append(Entry(Utc(2026, 12, 12)));
        Assert.Same(stored, received);
    }

    [Fact]
    public void ConcurrentAppendsFromManyThreadsLoseNoLines()
    {
        var store = new HistoryStore(_dir);
        const int threads = 8, perThread = 100;
        var ts = Utc(2026, 12, 12);

        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, t =>
        {
            for (var i = 0; i < perThread; i++)
                store.Append(Entry(ts.AddSeconds(t * perThread + i)));
        });

        var result = store.Query();
        Assert.Equal(threads * perThread, result.Entries.Count);
        Assert.Equal(0, result.CorruptLines);
        Assert.Equal(threads * perThread, result.Entries.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public async Task TwoStoresActingAsTwoProcessesLoseNoLines()
    {
        // Dos instancias no comparten el candado en memoria: solo el bloqueo del archivo del SO las coordina,
        // igual que la app y el escaneo programado en procesos separados.
        var app = new HistoryStore(_dir, TimeSpan.FromSeconds(10));
        var scheduled = new HistoryStore(_dir, TimeSpan.FromSeconds(10));
        const int perWriter = 300;
        var ts = Utc(2026, 12, 12);
        using var start = new Barrier(4);

        void Write(HistoryStore store, int offset)
        {
            start.SignalAndWait();
            for (var i = 0; i < perWriter; i++)
            {
                // Mezcla de meses y una línea larga para que una escritura parcial se notara.
                var entry = new HistoryEntry
                {
                    Timestamp = ts.AddDays(-(i % 40)).AddSeconds(offset + i),
                    Kind = HistoryKind.ScanFinished,
                    Details = { ["path"] = new string('x', 2000) },
                };
                store.Append(entry);
            }
        }

        var tasks = new[]
        {
            Task.Factory.StartNew(() => Write(app, 0), TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(() => Write(app, 100_000), TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(() => Write(scheduled, 200_000), TaskCreationOptions.LongRunning),
            Task.Factory.StartNew(() => Write(scheduled, 300_000), TaskCreationOptions.LongRunning),
        };
        await Task.WhenAll(tasks);

        var result = new HistoryStore(_dir).Query();
        Assert.Equal(0, result.CorruptLines);
        Assert.Equal(4 * perWriter, result.Entries.Count);
        Assert.All(result.Entries, e => Assert.Equal(2000, e.Details["path"].Length));
    }

    [Fact]
    public async Task DeleteWhileAppendingFromAnotherStoreLosesNothingOutsideRange()
    {
        var writer = new HistoryStore(_dir, TimeSpan.FromSeconds(10));
        var deleter = new HistoryStore(_dir, TimeSpan.FromSeconds(10));
        var old = Utc(2026, 12, 1);
        for (var i = 0; i < 50; i++)
            writer.Append(Entry(old.AddMinutes(i)));

        var newer = Utc(2026, 12, 10);
        var appendTask = Task.Run(() =>
        {
            for (var i = 0; i < 200; i++)
                writer.Append(Entry(newer.AddMinutes(i)));
        });
        var deleted = 0;
        var deleteTask = Task.Run(() =>
        {
            for (var i = 0; i < 10; i++)
                deleted += deleter.DeleteBefore(Utc(2026, 12, 5));
        });
        await Task.WhenAll(appendTask, deleteTask);

        var result = deleter.Query();
        Assert.Equal(50, deleted);
        Assert.Equal(200, result.Entries.Count);
        Assert.Equal(0, result.CorruptLines);
    }

    [Fact]
    public void LockTimeoutThrowsWhenSomeoneHoldsTheLock()
    {
        Directory.CreateDirectory(_dir);
        using var held = new FileStream(Path.Combine(_dir, "history.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        var store = new HistoryStore(_dir, TimeSpan.FromMilliseconds(200));
        Assert.Throws<TimeoutException>(() => store.Append(Entry(Utc(2026, 12, 12))));
    }
}
