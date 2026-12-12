using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.History;

namespace ClamAVSentinel.App.Tests;

public class HistoryViewModelTests
{
    [Fact]
    public void RangesStartWhereExpected()
    {
        var now = new DateTimeOffset(2026, 12, 12, 15, 30, 0, TimeSpan.FromHours(-5));
        Assert.Equal(new DateTimeOffset(2026, 12, 12, 0, 0, 0, TimeSpan.FromHours(-5)), HistoryViewModel.RangeStart(HistoryRange.Today, now));
        Assert.Equal(now.AddDays(-7), HistoryViewModel.RangeStart(HistoryRange.Last7, now));
        Assert.Null(HistoryViewModel.RangeStart(HistoryRange.All, now));
    }

    [Fact]
    public void GroupsCoverEveryKindExactlyOnceExceptGenericError()
    {
        var covered = new[] { HistoryGroup.Scans, HistoryGroup.Quarantine, HistoryGroup.Signatures }
            .SelectMany(g => HistoryViewModel.KindsFor(g)!).ToList();
        Assert.Equal(covered.Count, covered.Distinct().Count());
        foreach (var kind in Enum.GetValues<HistoryKind>().Where(k => k != HistoryKind.Error))
            Assert.Contains(kind, covered);
        Assert.Null(HistoryViewModel.KindsFor(HistoryGroup.All));
    }

    [Fact]
    public void EveryHistoryKindHasATranslatedName()
    {
        foreach (var kind in Enum.GetValues<HistoryKind>())
            Assert.False(ClamAVSentinel.Core.Localization.Strings.Get("Kind" + kind).StartsWith('['), $"Falta Kind{kind}");
    }
}
