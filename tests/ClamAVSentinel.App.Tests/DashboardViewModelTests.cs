using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.Engine.Signatures;

namespace ClamAVSentinel.App.Tests;

public class DashboardViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 12, 0, 0, TimeSpan.Zero);

    private static SignatureInfo Sigs(params (string Name, int AgeDays)[] dbs) =>
        new(dbs.Select(d => new SignatureDatabase(d.Name, d.Name + ".cvd", 1, 10, Now.AddDays(-d.AgeDays), 1, 100)).ToList());

    [Fact]
    public void MissingEngineWinsOverEverything() =>
        Assert.Equal(DashboardCondition.EngineMissing, DashboardViewModel.Evaluate(false, Sigs(), true, Now, out _));

    [Fact]
    public void NoSignaturesIsNotReady() =>
        Assert.Equal(DashboardCondition.NoSignatures, DashboardViewModel.Evaluate(true, Sigs(("bytecode", 0)), false, Now, out _));

    [Fact]
    public void OldSignaturesUseTheNewestDatabase()
    {
        // main es viejo siempre; lo que cuenta es daily.
        Assert.Equal(DashboardCondition.Ready, DashboardViewModel.Evaluate(true, Sigs(("main", 200), ("daily", 1)), false, Now, out var age));
        Assert.Equal(1, age);
        Assert.Equal(DashboardCondition.OldSignatures, DashboardViewModel.Evaluate(true, Sigs(("main", 200), ("daily", 5)), false, Now, out age));
        Assert.Equal(5, age);
    }

    [Fact]
    public void EngineErrorIsShownWhenSignaturesAreFine() =>
        Assert.Equal(DashboardCondition.EngineError, DashboardViewModel.Evaluate(true, Sigs(("daily", 0)), true, Now, out _));
}

public class EngineServiceTests
{
    [Theory]
    [InlineData(" Time:    0.1s, ETA:    0.0s [====>   ]  231.71KiB/275.10KiB", true)]
    [InlineData("daily.cvd updated (version: 27481, sigs: 2000000)", false)]
    [InlineData("Testing database: 'C:\\Time: x'", false)]
    public void FreshclamProgressLinesAreFiltered(string line, bool expected) =>
        Assert.Equal(expected, ClamAVSentinel.App.Services.EngineService.IsProgressLine(line));
}
