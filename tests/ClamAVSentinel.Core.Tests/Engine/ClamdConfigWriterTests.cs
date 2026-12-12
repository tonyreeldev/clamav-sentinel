using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ClamdConfigWriterTests
{
    private const long Mb = 1024 * 1024;

    private static string[] Lines(string conf) => conf.Split('\n', StringSplitOptions.RemoveEmptyEntries);

    [Fact]
    public void ModoTcp_Windows()
    {
        var conf = ClamdConfigWriter.Build(new ClamdConfigOptions(
            @"C:\Users\Tony Reel\AppData\Local\ClamAVSentinel\clamav\db",
            ClamdEndpoint.Tcp(51234),
            @"C:\Users\Tony Reel\AppData\Local\ClamAVSentinel\clamav\clamd.log",
            400 * Mb,
            1024 * Mb));
        var lines = Lines(conf);

        Assert.Contains(@"DatabaseDirectory C:\Users\Tony Reel\AppData\Local\ClamAVSentinel\clamav\db", lines);
        Assert.Contains("TCPSocket 51234", lines);
        Assert.Contains("TCPAddr 127.0.0.1", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("LocalSocket", StringComparison.Ordinal));
        Assert.Contains(@"LogFile C:\Users\Tony Reel\AppData\Local\ClamAVSentinel\clamav\clamd.log", lines);
        Assert.Contains("MaxFileSize 400M", lines);
        Assert.Contains("MaxScanSize 1024M", lines);
        Assert.Contains("AlertExceedsMax yes", lines);
        Assert.Contains("SelfCheck 600", lines);
        Assert.Contains("Foreground yes", lines);
        Assert.Contains("MaxThreads 8", lines);
    }

    [Fact]
    public void ModoSocketUnix_macOS()
    {
        var conf = ClamdConfigWriter.Build(new ClamdConfigOptions(
            "/Users/t/Library/Application Support/ClamAVSentinel/clamav/db",
            ClamdEndpoint.UnixSocket("/Users/t/Library/Application Support/ClamAVSentinel/clamav/clamd.sock"),
            "/Users/t/Library/Application Support/ClamAVSentinel/clamav/clamd.log",
            400 * Mb,
            1024 * Mb)
        {
            MaxConnections = 12,
            MaxThreads = 4,
        });
        var lines = Lines(conf);

        Assert.Contains("LocalSocket /Users/t/Library/Application Support/ClamAVSentinel/clamav/clamd.sock", lines);
        Assert.Contains("LocalSocketMode 600", lines);
        Assert.DoesNotContain(lines, l => l.StartsWith("TCP", StringComparison.Ordinal));
        // MaxThreads siempre por encima de las conexiones en paralelo.
        Assert.Contains("MaxThreads 13", lines);
        Assert.Contains("AlertExceedsMax yes", lines);
    }

    [Fact]
    public void OpcionesDeAnalisis_PorDefectoActivas()
    {
        var lines = Lines(ClamdConfigWriter.Build(new ClamdConfigOptions("/db", ClamdEndpoint.Tcp(1000), "/log", Mb, Mb)));

        Assert.Contains("ScanArchive yes", lines);
        Assert.Contains("DetectPUA yes", lines);
        Assert.Contains("HeuristicAlerts yes", lines);
    }

    [Fact]
    public void OpcionesDeAnalisis_DesactivadasSeEscribenComoNo()
    {
        var lines = Lines(ClamdConfigWriter.Build(new ClamdConfigOptions("/db", ClamdEndpoint.Tcp(1000), "/log", Mb, Mb)
        {
            ScanArchive = false,
            DetectPua = false,
            HeuristicAlerts = false,
        }));

        Assert.Contains("ScanArchive no", lines);
        Assert.Contains("DetectPUA no", lines);
        Assert.Contains("HeuristicAlerts no", lines);
    }

    [Fact]
    public void TamanoNoMultiploDeMb_EnBytes() => Assert.Equal("1500", ClamdConfigWriter.FormatSize(1500));

    [Theory]
    [InlineData(0L)]
    [InlineData(5L * 1024 * 1024 * 1024)]
    public void LimitesInvalidos_SeRechazan(long size) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => ClamdConfigWriter.Build(
            new ClamdConfigOptions("/db", ClamdEndpoint.Tcp(1000), "/log", size, 1024 * Mb)));

    [Fact]
    public void SaltoDeLineaEnRuta_SeRechaza() =>
        Assert.Throws<ArgumentException>(() => ClamdConfigWriter.Build(
            new ClamdConfigOptions("/db\nTCPAddr 0.0.0.0", ClamdEndpoint.Tcp(1000), "/log", Mb, Mb)));
}
