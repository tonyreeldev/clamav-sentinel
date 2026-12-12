namespace ClamAVSentinel.App.Tests;

public class SmokeTests
{
    [Fact]
    public void ProjectLoads() => Assert.NotNull(typeof(SmokeTests).Assembly);
}
