using ClamAVSentinel.Core.Paths;

namespace ClamAVSentinel.Core.Tests;

public class AppPathsTests
{
    [Fact]
    public void ExplicitRoot_DerivesAllFolders()
    {
        using var tmp = new TempDir();
        var paths = new AppPaths(tmp.Path);

        Assert.Equal(Path.Combine(tmp.Path, "settings.json"), paths.SettingsFile);
        Assert.Equal(Path.Combine(tmp.Path, "clamav", "database"), paths.DatabaseDir);
        Assert.StartsWith(paths.ClamAvDir, paths.DatabaseDir);
        Assert.Equal(Path.Combine(tmp.Path, "quarantine"), paths.QuarantineDir);
    }

    [Fact]
    public void EnsureCreated_CreatesFoldersAndIsIdempotent()
    {
        using var tmp = new TempDir();
        var paths = new AppPaths(Path.Combine(tmp.Path, "root"));

        paths.EnsureCreated();
        paths.EnsureCreated();

        foreach (var dir in new[] { paths.Root, paths.HistoryDir, paths.LogsDir, paths.ClamAvDir, paths.DatabaseDir, paths.QuarantineDir })
            Assert.True(Directory.Exists(dir), dir);
    }

    [Fact]
    public void ForCurrentUser_UsesLocalNotRoamingOnWindows()
    {
        var root = AppPaths.ForCurrentUser().Root;
        if (OperatingSystem.IsWindows())
        {
            var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
            Assert.Equal(Path.Combine(local, "ClamAVSentinel"), root);
            Assert.DoesNotContain("Roaming", root, StringComparison.OrdinalIgnoreCase);
        }
        else if (OperatingSystem.IsMacOS())
        {
            Assert.EndsWith(Path.Combine("Library", "Application Support", "ClamAVSentinel"), root);
        }
        else
        {
            Assert.EndsWith("clamav-sentinel", root);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("relativo/datos")]
    public void LinuxDataHome_FallsBackToLocalShare(string? xdg)
    {
        var home = Path.Combine(Path.GetTempPath(), "home");
        Assert.Equal(Path.Combine(home, ".local", "share"), AppPaths.LinuxDataHome(xdg, home));
    }

    [Fact]
    public void LinuxDataHome_UsesAbsoluteXdg()
    {
        var xdg = Path.Combine(Path.GetTempPath(), "xdg");
        Assert.Equal(xdg, AppPaths.LinuxDataHome(xdg, "/home/x"));
    }
}
