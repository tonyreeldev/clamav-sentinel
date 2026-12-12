using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests.Scheduling;

/// <summary>
/// XML de Task Scheduler y plist de launchd comparados con archivos revisados a mano. Los XML de Windows se
/// registraron de verdad con <c>schtasks /create /xml</c> el 12/12/2026 (Windows 11) y se aceptaron.
/// </summary>
public class SchedulerFilesTests
{
    public static TheoryData<string, Func<string>> WindowsCases => new()
    {
        { "task-daily.xml", () => WindowsTaskXml.Generate(Samples.Daily, Samples.WindowsExe) },
        { "task-weekly.xml", () => WindowsTaskXml.Generate(Samples.Weekly(DayOfWeek.Wednesday), Samples.WindowsExe) },
        { "task-monthly-15.xml", () => WindowsTaskXml.Generate(Samples.Monthly(15), Samples.WindowsExe) },
        { "task-monthly-31.xml", () => WindowsTaskXml.Generate(Samples.Monthly(31), Samples.WindowsExe) },
    };

    public static TheoryData<string, Func<string>> MacCases => new()
    {
        { "agent-daily.plist", () => LaunchAgentPlist.Generate(Samples.Daily, Samples.MacExe) },
        { "agent-weekly.plist", () => LaunchAgentPlist.Generate(Samples.Weekly(DayOfWeek.Sunday), Samples.MacExe) },
        { "agent-monthly-15.plist", () => LaunchAgentPlist.Generate(Samples.Monthly(15), Samples.MacExe) },
        { "agent-monthly-31.plist", () => LaunchAgentPlist.Generate(Samples.Monthly(31), Samples.MacExe) },
    };

    [Theory]
    [MemberData(nameof(WindowsCases))]
    public void TaskXml_IgualAlEsperado(string expected, Func<string> generate) =>
        Assert.Equal(Samples.Expected(expected), Samples.Normalize(generate()));

    [Theory]
    [MemberData(nameof(MacCases))]
    public void Plist_IgualAlEsperado(string expected, Func<string> generate) =>
        Assert.Equal(Samples.Expected(expected), Samples.Normalize(generate()));

    [Fact]
    public void TaskXml_EscapaLaRutaYLaPoneEntreComillas()
    {
        var xml = WindowsTaskXml.Generate(Samples.Daily, Samples.WindowsExe);
        Assert.Contains("<Command>\"C:\\Program Files\\ClamAV Sentinel &amp; Ñandú &lt;beta&gt;\\ClamAVSentinel.exe\"</Command>", xml);
        Assert.Contains("<StartWhenAvailable>true</StartWhenAvailable>", xml);
        Assert.Contains("<DisallowStartIfOnBatteries>false</DisallowStartIfOnBatteries>", xml);
    }

    [Theory]
    [InlineData("ClamAVSentinel.exe")]
    [InlineData(@"relativa\ClamAVSentinel.exe")]
    [InlineData("C:\\con\"comilla\\app.exe")]
    [InlineData("")]
    public void TaskXml_RechazaRutasNoAbsolutasOConComillas(string exe) =>
        Assert.ThrowsAny<ArgumentException>(() => WindowsTaskXml.Generate(Samples.Daily, exe));

    [Fact]
    public void Plist_CadaArgumentoVaAparte()
    {
        var plist = LaunchAgentPlist.Generate(Samples.Daily, Samples.MacExe);
        Assert.Contains("<string>--scheduled</string>", plist);
        Assert.Contains($"<string>{Samples.Id:D}</string>", plist);
        Assert.Contains("<false />", plist);
    }

    [Fact]
    public void NombresYEtiquetas()
    {
        Assert.Equal(@"\ClamAV Sentinel\3f2b8c1e-7a4d-4e9b-9c0a-5d6e7f809a1b", WindowsTaskXml.TaskName(Samples.Id));
        Assert.Equal("com.tonyreel.clamavsentinel.scan.3f2b8c1e-7a4d-4e9b-9c0a-5d6e7f809a1b.plist", LaunchAgentPlist.FileName(Samples.Id));
    }
}
