using System.Globalization;
using System.Xml.Linq;

namespace ClamAVSentinel.App.Tests;

/// <summary>Comprueba que los pares texto/fondo de Tokens.axaml cumplen WCAG AA (4,5:1) en claro y oscuro.</summary>
public class ContrastTests
{
    public static TheoryData<string, string, string> Pairs()
    {
        var data = new TheoryData<string, string, string>();
        string[][] pairs =
        [
            ["OnSurface", "Background"], ["OnSurface", "SurfaceLowest"], ["OnSurface", "SurfaceContainer"],
            ["OnSurfaceVariant", "SurfaceLowest"], ["OnSurfaceVariant", "SurfaceContainer"],
            ["OnPrimary", "Primary"], ["PrimaryText", "SurfaceLowest"], ["OnPrimaryContainer", "PrimaryContainer"],
            ["OnSuccessContainer", "SuccessContainer"], ["OnWarningContainer", "WarningContainer"],
            ["OnErrorContainer", "ErrorContainer"], ["OnErrorFill", "ErrorFill"],
            ["Error", "SurfaceLowest"], ["Success", "SurfaceLowest"], ["Warning", "SurfaceLowest"],
            ["OnConsole", "Console"],
        ];
        foreach (var theme in new[] { "Light", "Dark" })
            foreach (var p in pairs)
                data.Add(theme, p[0], p[1]);
        return data;
    }

    [Theory]
    [MemberData(nameof(Pairs))]
    public void TextPairsMeetAa(string theme, string foreground, string background)
    {
        var colors = LoadTheme(theme);
        var ratio = Contrast(colors[foreground], colors[background]);
        Assert.True(ratio >= 4.5, $"{theme}: {foreground} sobre {background} = {ratio:F2}:1 (< 4,5)");
    }

    private static Dictionary<string, string> LoadTheme(string theme)
    {
        var path = Path.Combine(RepoRoot(), "src", "ClamAVSentinel.App", "Styles", "Tokens.axaml");
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var doc = XDocument.Load(path);
        var dict = doc.Descendants().First(e => e.Name.LocalName == "ResourceDictionary" && (string?)e.Attribute(x + "Key") == theme);
        return dict.Elements().ToDictionary(e => (string)e.Attribute(x + "Key")!, e => (string)e.Attribute("Color")!);
    }

    private static string RepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "ClamAVSentinel.slnx")))
            dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("No se encontró la raíz del repo");
    }

    private static double Contrast(string a, string b)
    {
        var (l1, l2) = (Luminance(a), Luminance(b));
        return (Math.Max(l1, l2) + 0.05) / (Math.Min(l1, l2) + 0.05);
    }

    private static double Luminance(string hex)
    {
        double Channel(int i)
        {
            var c = int.Parse(hex.AsSpan(1 + i * 2, 2), NumberStyles.HexNumber) / 255.0;
            return c <= 0.03928 ? c / 12.92 : Math.Pow((c + 0.055) / 1.055, 2.4);
        }
        return 0.2126 * Channel(0) + 0.7152 * Channel(1) + 0.0722 * Channel(2);
    }
}
