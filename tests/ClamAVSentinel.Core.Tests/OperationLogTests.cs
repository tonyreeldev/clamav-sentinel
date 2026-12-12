using ClamAVSentinel.Core.Logging;

namespace ClamAVSentinel.Core.Tests;

public sealed class OperationLogTests : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "clamav-sentinel-tests", "logs-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_dir))
            Directory.Delete(_dir, recursive: true);
    }

    [Fact]
    public void CreateWritesTimestampedLinesUnderCategory()
    {
        Guid id;
        using (var log = OperationLog.Create(_dir, "scan"))
        {
            id = log.Id;
            Assert.Equal(Path.Combine(_dir, "scan", id.ToString("D") + ".log"), log.FilePath);
            log.Write("inicio");
            log.Write("línea 1\nlínea 2");
        }

        var text = OperationLog.Read(_dir, "scan", id.ToString());
        Assert.NotNull(text);
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(3, lines.Length);
        Assert.Matches(@"^\[\d{4}-\d{2}-\d{2}T\d{2}:\d{2}:\d{2}\.\d{3}Z\] inicio$", lines[0]);
        Assert.EndsWith("] línea 1", lines[1]);
        Assert.Equal("    línea 2", lines[2]);
    }

    [Fact]
    public void CanReadWhileStillWriting()
    {
        using var log = OperationLog.Create(_dir, "update");
        log.Write("descargando");
        Assert.Contains("descargando", OperationLog.Read(_dir, "update", log.Id.ToString()));
    }

    [Fact]
    public void ConcurrentWritesKeepWholeLines()
    {
        Guid id;
        using (var log = OperationLog.Create(_dir, "scan"))
        {
            id = log.Id;
            Parallel.For(0, 500, i => log.Write($"mensaje {i}"));
        }

        var lines = OperationLog.Read(_dir, "scan", id.ToString())!.Split('\n', StringSplitOptions.RemoveEmptyEntries);
        Assert.Equal(500, lines.Length);
        Assert.All(lines, l => Assert.Matches(@"^\[[^\]]+\] mensaje \d+$", l));
    }

    [Fact]
    public void WriteAfterDisposeThrows()
    {
        var log = OperationLog.Create(_dir, "scan");
        log.Dispose();
        log.Dispose();
        Assert.Throws<ObjectDisposedException>(() => log.Write("x"));
    }

    [Fact]
    public void ReadReturnsNullWhenMissing()
    {
        Assert.Null(OperationLog.Read(_dir, "scan", Guid.NewGuid().ToString()));
    }

    [Theory]
    [InlineData(@"..\x")]
    [InlineData("../x")]
    [InlineData(@"..\..\settings")]
    [InlineData("not-a-guid")]
    [InlineData("")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("{6f9619ff-8b86-d011-b42d-00cf4fc964ff}")]
    [InlineData("6f9619ff-8b86-d011-b42d-00cf4fc964ff/../x")]
    [InlineData(" 6f9619ff-8b86-d011-b42d-00cf4fc964ff")]
    public void InvalidIdsAreRejected(string id)
    {
        Assert.False(OperationLog.IsValidId(id));
        Assert.Null(OperationLog.Read(_dir, "scan", id));
    }

    [Fact]
    public void TraversalIdNeverReadsOutsideLogs()
    {
        // Un archivo que un id manipulado intentaría alcanzar.
        Directory.CreateDirectory(_dir);
        File.WriteAllText(Path.Combine(_dir, "secreto.log"), "no");
        Assert.Null(OperationLog.Read(_dir, "scan", @"..\secreto"));
        Assert.Null(OperationLog.Read(_dir, "scan", "../secreto"));
    }

    [Theory]
    [InlineData("..")]
    [InlineData(@"a\b")]
    [InlineData("a/b")]
    [InlineData("")]
    public void InvalidCategoriesAreRejected(string category)
    {
        Assert.False(OperationLog.IsValidCategory(category));
        Assert.Throws<ArgumentException>(() => OperationLog.Create(_dir, category));
        Assert.Null(OperationLog.Read(_dir, category, Guid.NewGuid().ToString()));
    }

    [Fact]
    public void IdIsCaseInsensitive()
    {
        using var log = OperationLog.Create(_dir, "scan");
        log.Write("x");
        Assert.NotNull(OperationLog.Read(_dir, "scan", log.Id.ToString().ToUpperInvariant()));
    }
}
