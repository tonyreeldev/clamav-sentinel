using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.RealTime;

public class RealTimeFoldersTests
{
    private static readonly string Home = Path.Combine(Path.GetTempPath(), "casa");
    private static readonly string Downloads = Path.Combine(Home, "Downloads");
    private static readonly string Desktop = Path.Combine(Home, "Desktop");
    private static readonly string Documents = Path.Combine(Home, "Documents");

    private static IEnumerable<string> Defaults(ProtectionModeSetting mode) =>
        mode == ProtectionModeSetting.Suite ? [Downloads, Desktop, Documents] : [Downloads, Desktop];

    [Fact]
    public void Complemento_SoloDescargasYEscritorio() =>
        Assert.Equivalent(new[] { Downloads, Desktop }, RealTimeFolders.For(ProtectionModeSetting.Complement, defaults: Defaults, ignoreCase: true), strict: true);

    [Fact]
    public void Suite_SumaDocumentos() =>
        Assert.Contains(Documents, RealTimeFolders.For(ProtectionModeSetting.Suite, defaults: Defaults, ignoreCase: true));

    [Fact]
    public void Extras_SinDuplicadosNiAnidadas()
    {
        var extra = Path.Combine(Home, "Proyectos");
        var folders = RealTimeFolders.For(
            ProtectionModeSetting.Complement,
            [extra, Path.Combine(Downloads, "sub"), Downloads.ToUpperInvariant(), "  "],
            Defaults,
            ignoreCase: true);
        Assert.Equal(3, folders.Count);
        Assert.Contains(extra, folders);
        Assert.DoesNotContain(folders, f => f.EndsWith("sub", StringComparison.Ordinal));
    }

    [Fact]
    public void Resolve_SeparaLasQueFaltan()
    {
        var plan = RealTimeFolders.Resolve([Downloads, Desktop], p => p == Downloads, ignoreCase: true);
        Assert.Equal([Downloads], plan.Existing);
        Assert.Equal([Desktop], plan.Missing);
    }

    [Fact]
    public void Outlook_CarpetaDeAdjuntos_SoloEnWindows()
    {
        Assert.Equal(
            Path.Combine(@"C:\Users\Demo\AppData\Local", "Microsoft", "Windows", "INetCache", "Content.Outlook"),
            RealTimeFolders.OutlookAttachmentFolder(@"C:\Users\Demo\AppData\Local", isWindows: true));
        Assert.Null(RealTimeFolders.OutlookAttachmentFolder("/Users/demo/Library", isWindows: false));
        Assert.Null(RealTimeFolders.OutlookAttachmentFolder("", isWindows: true));
    }

    [Fact]
    public void Outlook_SeVigilaSiExiste()
    {
        var outlook = RealTimeFolders.OutlookAttachmentFolder(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), OperatingSystem.IsWindows());
        var expected = outlook is not null && Directory.Exists(outlook);
        Assert.Equal(expected, RealTimeFolders.DefaultFolders(ProtectionModeSetting.Complement).Contains(outlook));
    }
}
