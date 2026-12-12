using ClamAVSentinel.Core.Engine;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ClamAvLocatorTests
{
    private const char Sep = ';';

    private static void FakeClamAv(string dir, params string[] names)
    {
        foreach (var n in names)
        {
            TempDir.Touch(dir, n + ".exe");
        }
    }

    [Fact]
    public void CarpetaConocida_GanaAlPath()
    {
        using var tmp = new TempDir();
        var known = tmp.Sub("ProgramFiles-ClamAV");
        var onPath = tmp.Sub("en-path");
        FakeClamAv(known, "clamscan", "clamd", "freshclam");
        FakeClamAv(onPath, "clamscan", "clamd", "freshclam");

        var result = new ClamAvLocator([known], onPath, ".exe", Sep).Locate();

        Assert.NotNull(result);
        Assert.Equal(ClamAvSource.KnownLocation, result.Source);
        Assert.Equal(Path.Combine(known, "clamscan.exe"), result.ClamscanPath);
        Assert.Equal(Path.Combine(known, "clamd.exe"), result.ClamdPath);
        Assert.Equal(Path.Combine(known, "freshclam.exe"), result.FreshclamPath);
    }

    [Fact]
    public void SinCarpetaConocida_UsaPathEInformaLaFuente()
    {
        using var tmp = new TempDir();
        var onPath = tmp.Sub("en-path");
        FakeClamAv(onPath, "clamscan");

        var result = new ClamAvLocator([tmp.Sub("vacia")], "C:\\no-existe" + Sep + onPath, ".exe", Sep).Locate();

        Assert.NotNull(result);
        Assert.Equal(ClamAvSource.Path, result.Source);
        Assert.Equal(Path.Combine(onPath, "clamscan.exe"), result.ClamscanPath);
        Assert.Null(result.ClamdPath);
    }

    [Fact]
    public void EntradasRelativasDelPath_SeIgnoran()
    {
        using var tmp = new TempDir();
        var dir = tmp.Sub("relativa");
        FakeClamAv(dir, "clamscan");
        var relative = Path.GetRelativePath(Environment.CurrentDirectory, dir);
        Assert.False(Path.IsPathFullyQualified(relative));

        var result = new ClamAvLocator([], "." + Sep + relative + Sep + "bin", ".exe", Sep).Locate();

        Assert.Null(result);
        Assert.Empty(ClamAvLocator.ParsePath(". ; bin ;" + relative, Sep));
    }

    [Fact]
    public void ClamdEnSbin_SeEncuentraPorSeparado()
    {
        using var tmp = new TempDir();
        var bin = tmp.Sub("bin");
        var sbin = tmp.Sub("sbin");
        FakeClamAv(bin, "clamscan", "freshclam");
        FakeClamAv(sbin, "clamd");

        var result = new ClamAvLocator([bin, sbin], null, ".exe", Sep).Locate();

        Assert.NotNull(result);
        Assert.Equal(Path.Combine(bin, "clamscan.exe"), result.ClamscanPath);
        Assert.Equal(Path.Combine(sbin, "clamd.exe"), result.ClamdPath);
        Assert.Equal(ClamAvSource.KnownLocation, result.Source);
    }

    [Fact]
    public void SinClamscan_DevuelveNull()
    {
        using var tmp = new TempDir();
        var known = tmp.Sub("solo-clamd");
        FakeClamAv(known, "clamd");

        Assert.Null(new ClamAvLocator([known], null, ".exe", Sep).Locate());
    }
}
