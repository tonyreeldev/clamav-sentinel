using System.Globalization;
using System.Xml.Linq;
using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.Core.Tests;

public class LocalizationTests
{
    private static string LocalizationDir()
    {
        // Se sube desde bin/ hasta la raíz del repositorio para leer los .resx fuente.
        for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir is not null; dir = dir.Parent)
        {
            if (File.Exists(Path.Combine(dir.FullName, "ClamAVSentinel.slnx")))
                return Path.Combine(dir.FullName, "src", "ClamAVSentinel.Core", "Localization");
        }

        throw new InvalidOperationException("No se encontró ClamAVSentinel.slnx");
    }

    private static Dictionary<string, string> ReadResx(string fileName) =>
        XDocument.Load(Path.Combine(LocalizationDir(), fileName))
            .Root!.Elements("data")
            .ToDictionary(d => (string)d.Attribute("name")!, d => (string)d.Element("value")!);

    [Fact]
    public void EveryKeyExistsInBothLanguages()
    {
        var es = ReadResx("Strings.resx");
        var en = ReadResx("Strings.en.resx");

        Assert.NotEmpty(es);
        Assert.Empty(es.Keys.Except(en.Keys));
        Assert.Empty(en.Keys.Except(es.Keys));
        Assert.All(es.Concat(en), kv => Assert.False(string.IsNullOrWhiteSpace(kv.Value), kv.Key));
    }

    [Fact]
    public void PlaceholdersMatchBetweenLanguages()
    {
        var es = ReadResx("Strings.resx");
        var en = ReadResx("Strings.en.resx");
        static string Holes(string s) => string.Join(",", System.Text.RegularExpressions.Regex.Matches(s, @"\{\d+\}").Select(m => m.Value).Order());

        Assert.All(es, kv => Assert.Equal(Holes(kv.Value), Holes(en[kv.Key])));
    }

    [Fact]
    public void ResourceManager_ServesSpanishAndEnglish()
    {
        Assert.Equal("Rápido", Strings.Get("ScanTypeQuick", CultureInfo.GetCultureInfo("es")));
        Assert.Equal("Quick", Strings.Get("ScanTypeQuick", CultureInfo.GetCultureInfo("en-US")));
        // Un idioma sin satélite cae al neutro (español).
        Assert.Equal("Rápido", Strings.Get("ScanTypeQuick", CultureInfo.GetCultureInfo("fr-FR")));
        Assert.Equal("[NoExiste]", Strings.Get("NoExiste"));
    }

    [Fact]
    public void EveryKeyResolvesThroughResourceManager()
    {
        foreach (var key in ReadResx("Strings.resx").Keys)
        {
            Assert.NotNull(Strings.ResourceManager.GetString(key, CultureInfo.GetCultureInfo("es")));
            Assert.NotNull(Strings.ResourceManager.GetString(key, CultureInfo.GetCultureInfo("en")));
        }
    }

    [Theory]
    [InlineData("", "es-EC", "es")]
    [InlineData("", "es-ES", "es")]
    [InlineData("", "en-GB", "en")]
    [InlineData("", "fr-FR", "en")]
    [InlineData("", "", "en")]
    [InlineData(null, "pt-BR", "en")]
    [InlineData("es", "en-US", "es")]
    [InlineData("en", "es-EC", "en")]
    [InlineData("EN", "es-EC", "en")]
    [InlineData("es-MX", "de-DE", "es")]
    [InlineData("fr", "es-EC", "es")]
    [InlineData("fr", "de-DE", "en")]
    public void LanguageResolver_Cases(string? setting, string osCulture, string expected) =>
        Assert.Equal(expected, LanguageResolver.Resolve(setting, CultureInfo.GetCultureInfo(osCulture)));
}
