using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scanning;

public class ClamscanFallbackTests
{
    [Fact]
    public void Found_RutaConDosPuntosYEspacio_SinLista()
    {
        var line = ClamscanFallback.ParseLine("/Users/t/a: b/file: x.exe: Win.Test.EICAR_HDB-1 FOUND");

        Assert.Equal(ClamscanLineKind.Found, line.Kind);
        Assert.Equal("/Users/t/a: b/file: x.exe", line.Path);
        Assert.Equal("Win.Test.EICAR_HDB-1", line.Text);
    }

    [Fact]
    public void Found_Windows()
    {
        var line = ClamscanFallback.ParseLine(@"C:\Users\Tony Reel\Downloads\eicar.com: Eicar-Signature FOUND" + "\r");

        Assert.Equal(ClamscanLineKind.Found, line.Kind);
        Assert.Equal(@"C:\Users\Tony Reel\Downloads\eicar.com", line.Path);
        Assert.Equal("Eicar-Signature", line.Text);
    }

    [Fact]
    public void Error_ConRutaConocida_SeparaBienAunqueAmbosTenganDosPuntos()
    {
        var known = new HashSet<string> { "/tmp/a: b.txt" };

        var line = ClamscanFallback.ParseLine("/tmp/a: b.txt: lstat() failed: No such file ERROR", known.Contains);

        Assert.Equal(ClamscanLineKind.Error, line.Kind);
        Assert.Equal("/tmp/a: b.txt", line.Path);
        Assert.Equal("lstat() failed: No such file", line.Text);
    }

    [Fact]
    public void Found_ConRutaConocida()
    {
        var known = new HashSet<string> { "/tmp/x: y" };

        var line = ClamscanFallback.ParseLine("/tmp/x: y: PUA.Test FOUND", known.Contains);

        Assert.Equal("/tmp/x: y", line.Path);
        Assert.Equal("PUA.Test", line.Text);
    }

    [Fact]
    public void Error_SinRutaConocida_CortaEnElPrimerSeparador()
    {
        var line = ClamscanFallback.ParseLine("/tmp/f.txt: Can't open file: denied ERROR");

        Assert.Equal("/tmp/f.txt", line.Path);
        Assert.Equal("Can't open file: denied", line.Text);
    }

    [Fact]
    public void ErrorGeneral_YOtrasLineas()
    {
        Assert.Equal(ClamscanLineKind.Error, ClamscanFallback.ParseLine("ERROR: Can't open file or directory").Kind);
        Assert.Equal(ClamscanLineKind.Other, ClamscanFallback.ParseLine("LibClamAV Warning: something").Kind);
        Assert.Equal(ClamscanLineKind.Other, ClamscanFallback.ParseLine("").Kind);
    }

    [Fact]
    public void LimitesSuperados_SeReconocen()
    {
        var line = ClamscanFallback.ParseLine("/big.iso: Heuristics.Limits.Exceeded.MaxFileSize FOUND");

        Assert.True(ClamscanFallback.IsLimitsExceeded(line.Text));
        Assert.False(ClamscanFallback.IsLimitsExceeded("Win.Test.EICAR_HDB-1"));
    }

    [Fact]
    public void Argumentos_SegunAjustes()
    {
        var settings = AppSettings.Default with
        {
            DetectPua = false,
            HeuristicAlerts = true,
            ScanArchives = false,
            MaxFileSizeMb = 400,
            MaxScanSizeMb = 5000,
        };

        var args = ClamscanFallback.BuildArguments("/data/tmp/l.list", settings, "/data/db");

        Assert.Equal("--file-list=/data/tmp/l.list", args[0]);
        Assert.Contains("--no-summary", args);
        Assert.Contains("--infected", args);
        Assert.Contains("--detect-pua=no", args);
        Assert.Contains("--heuristic-alerts=yes", args);
        Assert.Contains("--scan-archive=no", args);
        Assert.Contains("--max-filesize=400M", args);
        // clamscan no acepta 4 GB o más.
        Assert.Contains("--max-scansize=4000M", args);
        Assert.Contains("--alert-exceeds-max=yes", args);
        Assert.Contains("--database=/data/db", args);
    }

    [Fact]
    public void Argumentos_SinBaseDeFirmasPropia()
    {
        var args = ClamscanFallback.BuildArguments("/l", AppSettings.Default, null);

        Assert.DoesNotContain(args, a => a.StartsWith("--database", StringComparison.Ordinal));
    }
}
