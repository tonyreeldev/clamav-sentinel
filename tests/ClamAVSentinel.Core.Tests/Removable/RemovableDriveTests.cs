using ClamAVSentinel.Core.Removable;

namespace ClamAVSentinel.Core.Tests.Removable;

public class RemovableDriveTests
{
    private static MountedDrive Usb(string root) => new(root, "USB", IsRemovable: true, IsNetwork: false, IsOptical: false, 1L << 30);

    [Fact]
    public void Filter_ExcludesFixedNetworkOpticalSystemAndIgnored()
    {
        Assert.True(RemovableDriveFilter.ShouldScan(Usb(OperatingSystem.IsWindows() ? @"E:\" : "/Volumes/USB")));
        Assert.False(RemovableDriveFilter.ShouldScan(Usb(@"D:\") with { IsRemovable = false }));
        Assert.False(RemovableDriveFilter.ShouldScan(Usb(@"Z:\") with { IsNetwork = true }));
        Assert.False(RemovableDriveFilter.ShouldScan(Usb(@"F:\") with { IsOptical = true }));
        Assert.False(RemovableDriveFilter.ShouldScan(Usb("/")));
        var ignoredRoot = OperatingSystem.IsWindows() ? @"G:\" : "/Volumes/Instalador";
        Assert.False(RemovableDriveFilter.ShouldScan(Usb(ignoredRoot), [ignoredRoot]));
        if (OperatingSystem.IsWindows())
            Assert.False(RemovableDriveFilter.ShouldScan(Usb(Path.GetPathRoot(Environment.SystemDirectory)!)));
    }

    [Fact]
    public void Arrived_OnlyNewRoots()
    {
        var before = new[] { Usb("/Volumes/A") };
        var now = new[] { Usb("/Volumes/A"), Usb("/Volumes/B") };
        var arrived = RemovableDriveFilter.Arrived(before, now);
        Assert.Equal("/Volumes/B", Assert.Single(arrived).RootPath);
    }

    private sealed class FakeSource : IMountedDriveSource
    {
        public List<MountedDrive> Drives { get; } = [];
        public IReadOnlyList<MountedDrive> GetDrives() => Drives.ToList();
    }

    [Fact]
    public void Watcher_RaisesOncePerMount_NotForDrivesPresentAtStart()
    {
        var root = OperatingSystem.IsWindows() ? @"E:\" : "/Volumes/USB";
        var source = new FakeSource();
        source.Drives.Add(Usb(OperatingSystem.IsWindows() ? @"H:\" : "/Volumes/Ya"));
        using var watcher = new RemovableDriveWatcher(source, TimeSpan.FromHours(1));
        var raised = new List<string>();
        watcher.DriveArrived += (_, d) => raised.Add(d.RootPath);
        watcher.Start();

        watcher.Poll();
        Assert.Empty(raised);

        source.Drives.Add(Usb(root));
        watcher.Poll();
        watcher.Poll();
        Assert.Equal([root], raised);

        // Se retira y se vuelve a conectar: nuevo aviso.
        source.Drives.RemoveAt(1);
        watcher.Poll();
        source.Drives.Add(Usb(root));
        watcher.Poll();
        Assert.Equal([root, root], raised);
    }

    [Fact]
    public void Planner_FirstLevelAll_DeepOnlyRisky_WithCap()
    {
        using var tmp = new TempDir();
        File.WriteAllText(tmp.File("foto.jpg"), "x");
        File.WriteAllText(tmp.File("leeme.txt"), "x");
        var sub = Directory.CreateDirectory(Path.Combine(tmp.Path, "carpeta", "más"));
        File.WriteAllText(Path.Combine(sub.FullName, "video.mp4"), "x");
        File.WriteAllText(Path.Combine(sub.FullName, "setup.EXE"), "x");
        File.WriteAllText(Path.Combine(sub.FullName, "factura.docm"), "x");

        var (files, truncated) = RemovableScanPlanner.Plan(tmp.Path);

        Assert.False(truncated);
        var names = files.Select(Path.GetFileName).Order().ToList();
        Assert.Equal(["factura.docm", "foto.jpg", "leeme.txt", "setup.EXE"], names);

        var (capped, cut) = RemovableScanPlanner.Plan(tmp.Path, maxFiles: 2);
        Assert.True(cut);
        Assert.Equal(2, capped.Count);
    }

    [Fact]
    public void Planner_MissingRoot_ReturnsEmpty() =>
        Assert.Empty(RemovableScanPlanner.Plan(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"))).Files);

    [Fact]
    public void SystemSource_DoesNotThrow() => _ = new SystemMountedDriveSource().GetDrives();
}
