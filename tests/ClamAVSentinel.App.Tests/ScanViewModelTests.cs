using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Scanning;

namespace ClamAVSentinel.App.Tests;

public class ScanViewModelTests
{
    private static ScanProgress Progress(Guid id, int scanned, int? total = 100) =>
        new(id, ScanState.Running, "C:\\x.exe", scanned, total, 10, 0, 0, 0, TimeSpan.FromSeconds(5), TimeSpan.FromSeconds(30));

    [Fact]
    public void CustomScanNeedsTargets()
    {
        var vm = new ScanViewModel();
        vm.Prepare(HistoryScanType.Custom);
        Assert.False(vm.StartCommand.CanExecute(null));
        vm.AddTargets(["C:\\Datos"]);
        Assert.True(vm.StartCommand.CanExecute(null));
        vm.RemoveTargetCommand.Execute("C:\\Datos");
        Assert.False(vm.StartCommand.CanExecute(null));
    }

    [Fact]
    public void DuplicateTargetsAreIgnored()
    {
        var vm = new ScanViewModel();
        vm.AddTargets(["C:\\Datos", "c:\\datos", "", "D:\\Otro"]);
        Assert.Equal(2, vm.Targets.Count);
    }

    [Fact]
    public void PrepareMapsDashboardTypes()
    {
        var vm = new ScanViewModel();
        vm.Prepare(HistoryScanType.Full);
        Assert.Equal(ScanType.Full, vm.SelectedType);
        vm.Prepare(HistoryScanType.Quick);
        Assert.Equal(ScanType.Quick, vm.SelectedType);
        vm.Prepare(null);
        Assert.Equal(ScanType.Custom, vm.SelectedType);
    }

    [Fact]
    public void EventsFromAnotherSessionAreIgnored()
    {
        var vm = new ScanViewModel();
        var current = Guid.NewGuid();
        vm.FollowSession(current);
        vm.OnProgress(Progress(current, 50));
        Assert.Equal(50, vm.Percent);
        // Un análisis anterior que se está deteniendo sigue mandando eventos: no deben pisar al actual.
        vm.OnProgress(Progress(Guid.NewGuid(), 99));
        Assert.Equal(50, vm.Percent);
        vm.OnFinished(new ScanResult { Id = Guid.NewGuid(), Request = ScanRequest.Quick(), State = ScanState.Cancelled });
        Assert.Equal(ScanPhase.Running, vm.Phase);
        vm.OnFinished(new ScanResult { Id = current, Request = ScanRequest.Quick(), State = ScanState.Completed });
        Assert.Equal(ScanPhase.Finished, vm.Phase);
    }

    [Fact]
    public void UnknownTotalShowsCountingNotZeroPercent()
    {
        var vm = new ScanViewModel();
        var id = Guid.NewGuid();
        vm.FollowSession(id);
        vm.OnProgress(Progress(id, 10, total: null));
        Assert.True(vm.TotalUnknown);
        Assert.Equal(0, vm.Percent);
    }
}
