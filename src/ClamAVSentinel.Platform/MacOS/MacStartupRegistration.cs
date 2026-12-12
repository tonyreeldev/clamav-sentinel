using System.Xml;
using System.Xml.Linq;
using ClamAVSentinel.Core.Startup;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// LaunchAgent con RunAtLoad en ~/Library/LaunchAgents: macOS lo abre al iniciar sesión. No se carga con launchctl al
/// registrarlo (abriría otra instancia ahora mismo); vale desde el próximo inicio de sesión.
/// </summary>
public sealed class MacStartupRegistration : IStartupRegistration
{
    public const string Label = "com.tonyreel.clamavsentinel";

    private readonly string _plistPath;

    /// <param name="launchAgentsDirectory">null = ~/Library/LaunchAgents (otra carpeta en las pruebas).</param>
    public MacStartupRegistration(string? launchAgentsDirectory = null)
    {
        var dir = launchAgentsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
        _plistPath = Path.Combine(dir, Label + ".plist");
    }

    public string PlistPath => _plistPath;

    /// <summary>Plist del LaunchAgent (XML generado, sin concatenar rutas).</summary>
    public static string CreatePlist(string executablePath)
    {
        var doc = new XDocument(
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"),
                new XElement("dict",
                    new XElement("key", "Label"), new XElement("string", Label),
                    new XElement("key", "ProgramArguments"),
                    new XElement("array",
                        new XElement("string", executablePath),
                        new XElement("string", StartupSync.BackgroundArgument)),
                    new XElement("key", "RunAtLoad"), new XElement("true"),
                    new XElement("key", "ProcessType"), new XElement("string", "Interactive"))));
        var settings = new XmlWriterSettings { Indent = true, Encoding = new System.Text.UTF8Encoding(false), NewLineChars = "\n" };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
            doc.Save(writer);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    /// <summary>Primer elemento de ProgramArguments, o null si el plist no es nuestro o no se puede leer.</summary>
    public static string? ParseExecutable(string plist)
    {
        try
        {
            var dict = XDocument.Parse(plist, LoadOptions.None).Root?.Element("dict");
            var keys = dict?.Elements().ToList() ?? [];
            var i = keys.FindIndex(e => e.Name == "key" && e.Value == "ProgramArguments");
            return i >= 0 && i + 1 < keys.Count ? keys[i + 1].Elements("string").FirstOrDefault()?.Value : null;
        }
        catch (XmlException)
        {
            return null;
        }
    }

    public string? RegisteredExecutable() =>
        File.Exists(_plistPath) ? ParseExecutable(File.ReadAllText(_plistPath)) : null;

    public void Register(string executablePath)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_plistPath)!);
        var temp = _plistPath + ".tmp";
        File.WriteAllText(temp, CreatePlist(executablePath));
        File.Move(temp, _plistPath, overwrite: true);
    }

    public void Unregister()
    {
        if (File.Exists(_plistPath))
            File.Delete(_plistPath);
    }
}
