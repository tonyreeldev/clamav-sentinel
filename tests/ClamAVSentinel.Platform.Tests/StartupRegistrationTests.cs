using ClamAVSentinel.Core.Startup;
using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests;

public class StartupRegistrationTests
{
    [Theory]
    [InlineData(@"C:\Program Files\ClamAV Sentinel\ClamAVSentinel.exe")]
    [InlineData(@"C:\Users\Tony Reel\Ñandú & Cía\ClamAVSentinel.exe")]
    public void Windows_CommandLine_QuotesPath_AndParsesBack(string exe)
    {
        var line = WindowsStartupRegistration.CommandLine(exe);
        Assert.Equal($"\"{exe}\" --background", line);
        Assert.Equal(exe, WindowsStartupRegistration.ParseExecutable(line));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("", null)]
    [InlineData(@"C:\a.exe", @"C:\a.exe")]
    [InlineData(@"C:\a.exe --background", @"C:\a.exe")]
    [InlineData("\"", null)]
    public void Windows_ParseExecutable_Tolerant(string? line, string? expected) =>
        Assert.Equal(expected, WindowsStartupRegistration.ParseExecutable(line));

    [Fact]
    public void Mac_Plist_MatchesExpected_WithSpecialCharacters()
    {
        const string exe = "/Applications/ClamAV Sentinel & <Co>.app/Contents/MacOS/ClamAVSentinel";
        var plist = MacStartupRegistration.CreatePlist(exe);

        const string expected = """
            <?xml version="1.0" encoding="utf-8"?>
            <!DOCTYPE plist PUBLIC "-//Apple//DTD PLIST 1.0//EN" "http://www.apple.com/DTDs/PropertyList-1.0.dtd">
            <plist version="1.0">
              <dict>
                <key>Label</key>
                <string>com.tonyreel.clamavsentinel</string>
                <key>ProgramArguments</key>
                <array>
                  <string>/Applications/ClamAV Sentinel &amp; &lt;Co&gt;.app/Contents/MacOS/ClamAVSentinel</string>
                  <string>--background</string>
                </array>
                <key>RunAtLoad</key>
                <true />
                <key>ProcessType</key>
                <string>Interactive</string>
              </dict>
            </plist>
            """;
        Assert.Equal(expected.ReplaceLineEndings("\n"), plist.ReplaceLineEndings("\n"));
        Assert.Equal(exe, MacStartupRegistration.ParseExecutable(plist));
    }

    [Fact]
    public void Mac_Registration_WritesReadsAndRemoves()
    {
        var dir = Path.Combine(Path.GetTempPath(), "clamav-sentinel-tests", Guid.NewGuid().ToString("N"));
        try
        {
            var reg = new MacStartupRegistration(dir);
            Assert.Null(reg.RegisteredExecutable());
            Assert.Equal(StartupSyncResult.Registered, StartupSync.Apply(reg, true, "/Apps/a"));
            Assert.Equal("/Apps/a", reg.RegisteredExecutable());
            Assert.Equal(StartupSyncResult.Unchanged, StartupSync.Apply(reg, true, "/Apps/a"));
            Assert.Equal(StartupSyncResult.Updated, StartupSync.Apply(reg, true, "/Apps/b"));
            Assert.Equal("/Apps/b", reg.RegisteredExecutable());
            Assert.Equal(StartupSyncResult.Removed, StartupSync.Apply(reg, false, "/Apps/b"));
            Assert.False(File.Exists(reg.PlistPath));
            Assert.Equal(StartupSyncResult.Unchanged, StartupSync.Apply(reg, false, "/Apps/b"));
        }
        finally
        {
            if (Directory.Exists(dir))
                Directory.Delete(dir, recursive: true);
        }
    }

    [Fact]
    public void Windows_Registration_RealRegistry_InTestKey()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var keyPath = @"Software\ClamAVSentinelTests\Run-" + Guid.NewGuid().ToString("N");
        var reg = new WindowsStartupRegistration(keyPath, "Prueba");
        try
        {
            const string exe = @"C:\Program Files\ClamAV Sentinel\ClamAVSentinel.exe";
            Assert.Equal(StartupSyncResult.Registered, StartupSync.Apply(reg, true, exe));
            Assert.Equal(exe, reg.RegisteredExecutable());
            using (var key = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(keyPath))
                Assert.Equal($"\"{exe}\" --background", key!.GetValue("Prueba"));
            Assert.Equal(StartupSyncResult.Unchanged, StartupSync.Apply(reg, true, exe.ToUpperInvariant()));
            Assert.Equal(StartupSyncResult.Removed, StartupSync.Apply(reg, false, exe));
            Assert.Null(reg.RegisteredExecutable());
        }
        finally
        {
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\ClamAVSentinelTests", throwOnMissingSubKey: false);
        }
    }

    private sealed class Failing : IStartupRegistration
    {
        public string? RegisteredExecutable() => throw new UnauthorizedAccessException("no");
        public void Register(string executablePath) { }
        public void Unregister() { }
    }

    [Fact]
    public void Apply_ReportsFailure_WithoutThrowing()
    {
        Exception? seen = null;
        Assert.Equal(StartupSyncResult.Failed, StartupSync.Apply(new Failing(), true, "x", e => seen = e));
        Assert.IsType<UnauthorizedAccessException>(seen);
    }
}
