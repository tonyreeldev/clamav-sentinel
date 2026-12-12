using ClamAVSentinel.App.Services;

namespace ClamAVSentinel.App.Tests;

public class WindowPlacementTests
{
    // Áreas de trabajo típicas (pantalla menos la barra de tareas), en píxeles lógicos.
    private static readonly LogicalRect Laptop1366 = new(0, 0, 1366, 728);
    private static readonly LogicalRect FullHd = new(0, 0, 1920, 1040);
    private static readonly LogicalRect Uhd4K = new(0, 0, 3840, 2120);

    [Fact]
    public void LaptopKeepsStandardWidthButCapsHeightAt85Percent()
    {
        var (w, h) = WindowPlacement.InitialSize(Laptop1366);
        Assert.Equal(1120, w);
        Assert.Equal(Math.Round(728 * 0.85), h);
    }

    [Fact]
    public void FullHdOpensAtStandardSize()
    {
        Assert.Equal((1120d, 720d), WindowPlacement.InitialSize(FullHd));
    }

    [Fact]
    public void FourKDoesNotGrowBeyondStandardSize()
    {
        Assert.Equal((1120d, 720d), WindowPlacement.InitialSize(Uhd4K));
    }

    [Fact]
    public void TinyScreenNeverGoesBelowMinimumUnlessScreenIsSmaller()
    {
        var (w, h) = WindowPlacement.InitialSize(new LogicalRect(0, 0, 1000, 620));
        Assert.Equal(WindowPlacement.MinWidth, w);
        Assert.Equal(WindowPlacement.MinHeight, h);

        var (w2, h2) = WindowPlacement.InitialSize(new LogicalRect(0, 0, 800, 500));
        Assert.Equal(800, w2);
        Assert.Equal(500, h2);
    }

    [Fact]
    public void CenteredOnWorkArea()
    {
        var r = WindowPlacement.Centered(new LogicalRect(1920, 0, 1920, 1040));
        Assert.Equal(1920 + 400, r.X);
        Assert.Equal(160, r.Y);
    }

    [Fact]
    public void NothingSavedCentersOnPrimary()
    {
        var (bounds, max) = WindowPlacement.Resolve(null, [FullHd], FullHd);
        Assert.Equal(WindowPlacement.Centered(FullHd), bounds);
        Assert.False(max);
    }

    [Fact]
    public void SavedPositionOnConnectedScreenIsKept()
    {
        var saved = new SavedPlacement(2100, 100, 1000, 700, false);
        var second = new LogicalRect(1920, 0, 1920, 1040);
        var (bounds, _) = WindowPlacement.Resolve(saved, [FullHd, second], FullHd);
        Assert.Equal(new LogicalRect(2100, 100, 1000, 700), bounds);
    }

    [Fact]
    public void SavedPositionOnDisconnectedMonitorRecentersOnPrimary()
    {
        var saved = new SavedPlacement(4000, 100, 1000, 700, true);
        var (bounds, max) = WindowPlacement.Resolve(saved, [FullHd], FullHd);
        Assert.Equal(WindowPlacement.Centered(FullHd), bounds);
        Assert.True(max);
    }

    [Fact]
    public void SavedWindowLargerThanScreenIsShrunkAndMovedInside()
    {
        var saved = new SavedPlacement(-50, -20, 3000, 2000, false);
        var (bounds, _) = WindowPlacement.Resolve(saved, [Laptop1366], Laptop1366);
        Assert.Equal(new LogicalRect(0, 0, 1366, 728), bounds);
    }
}
