using ClamAVSentinel.Core.Updates;

namespace ClamAVSentinel.Core.Tests;

public class SignatureScheduleTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 21, 0, 0, TimeSpan.FromHours(-5));

    [Fact]
    public void SinIntentos_Toca() => Assert.True(SignatureSchedule.IsDue(null, false, 4, Now));

    [Theory]
    [InlineData(3.9, false, false)]
    [InlineData(4.0, false, true)]
    [InlineData(0.9, true, false)]
    [InlineData(1.0, true, true)]
    public void Intervalo_YReintentoTrasFallo(double hoursAgo, bool failed, bool due) =>
        Assert.Equal(due, SignatureSchedule.IsDue(Now.AddHours(-hoursAgo), failed, 4, Now));

    [Fact]
    public void Intervalo_NuncaBajaDeUnaHora() =>
        Assert.False(SignatureSchedule.IsDue(Now.AddMinutes(-30), false, 0, Now));
}

public class AppReleaseTests
{
    private const string Json = """
        {"tag_name":"v0.2.0","html_url":"https://github.com/tonyreeldev/clamav-sentinel/releases/tag/v0.2.0",
         "draft":false,"prerelease":false,"assets":[
          {"name":"ClamAVSentinel-0.2.0-setup-x64.exe","browser_download_url":"https://github.com/tonyreeldev/clamav-sentinel/releases/download/v0.2.0/ClamAVSentinel-0.2.0-setup-x64.exe"},
          {"name":"ClamAVSentinel-0.2.0-setup-x64.exe.sha256","browser_download_url":"https://github.com/tonyreeldev/clamav-sentinel/releases/download/v0.2.0/ClamAVSentinel-0.2.0-setup-x64.exe.sha256"}]}
        """;

    [Fact]
    public void Parse_TomaVersionInstaladorYSuma()
    {
        var r = AppRelease.Parse(Json, "-setup-x64.exe")!;
        Assert.Equal("0.2.0", r.Version);
        Assert.EndsWith("setup-x64.exe", r.InstallerUrl);
        Assert.EndsWith(".sha256", r.ChecksumUrl);
    }

    [Fact]
    public void Parse_SinInstaladorDeLaPlataforma()
    {
        var r = AppRelease.Parse(Json, null)!;
        Assert.Null(r.InstallerUrl);
        Assert.Null(r.ChecksumUrl);
    }

    [Theory]
    [InlineData("""{"tag_name":"v0.3.0","html_url":"https://github.com/x/y","prerelease":true}""")]
    [InlineData("""{"tag_name":"v0.3.0","html_url":"https://github.com/x/y","draft":true}""")]
    [InlineData("""{"tag_name":"nada","html_url":"https://github.com/x/y"}""")]
    [InlineData("""{"tag_name":"v0.3.0","html_url":"https://evil.example/x"}""")]
    [InlineData("no es json")]
    public void Parse_Rechaza(string json) => Assert.Null(AppRelease.Parse(json, "-setup-x64.exe"));

    [Fact]
    public void Parse_IgnoraDescargasFueraDeGitHub()
    {
        var json = Json.Replace("https://github.com/tonyreeldev/clamav-sentinel/releases/download", "https://evil.example");
        Assert.Null(AppRelease.Parse(json, "-setup-x64.exe")!.InstallerUrl);
    }

    [Theory]
    [InlineData("v0.2.0", "0.1.0", true)]
    [InlineData("0.1.0", "0.1.0", false)]
    [InlineData("v0.1", "0.1.0", false)]
    [InlineData("1.0.0", "0.9.9-beta+abc", true)]
    [InlineData("0.0.9", "0.1.0", false)]
    public void IsNewer(string latest, string current, bool newer) => Assert.Equal(newer, AppRelease.IsNewer(latest, current));

    [Fact]
    public void ParseChecksum()
    {
        var hash = new string('a', 64);
        Assert.Equal(hash, AppRelease.ParseChecksum(hash.ToUpperInvariant() + "  ClamAVSentinel-0.2.0-setup-x64.exe\n"));
        Assert.Null(AppRelease.ParseChecksum("abc  archivo"));
    }
}
