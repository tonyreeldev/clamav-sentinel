using System.Globalization;
using System.Text.Json;

namespace ClamAVSentinel.Core.Updates;

/// <summary>Publicación de la app en GitHub con el instalador de esta plataforma.</summary>
/// <param name="Version">Versión sin la "v" (p. ej. 0.2.0).</param>
/// <param name="PageUrl">Página de la publicación (novedades).</param>
/// <param name="InstallerUrl">Descarga del instalador; null si la publicación no trae uno para esta plataforma.</param>
/// <param name="InstallerName">Nombre del archivo del instalador.</param>
/// <param name="ChecksumUrl">Descarga del "&lt;instalador&gt;.sha256"; sin él no se instala solo (se abre la página).</param>
public sealed record AppRelease(string Version, string PageUrl, string? InstallerUrl, string? InstallerName, string? ChecksumUrl)
{
    /// <summary>Repositorio público donde se publica la app.</summary>
    public const string Repository = "tonyreeldev/clamav-sentinel";

    public static string LatestApiUrl => $"https://api.github.com/repos/{Repository}/releases/latest";

    /// <summary>
    /// Lee la respuesta de "releases/latest". Devuelve null si no es válida, es borrador o versión preliminar.
    /// <paramref name="installerSuffix"/> elige el instalador (p. ej. "-setup-x64.exe"); null = ninguno.
    /// </summary>
    public static AppRelease? Parse(string json, string? installerSuffix)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object
                || Bool(root, "draft") || Bool(root, "prerelease")
                || Str(root, "tag_name") is not { Length: > 0 } tag
                || NormalizeVersion(tag) is not { } version
                || Str(root, "html_url") is not { } page
                || !page.StartsWith("https://github.com/", StringComparison.Ordinal))
                return null;
            string? url = null, name = null, checksum = null;
            if (installerSuffix is not null && root.TryGetProperty("assets", out var assets) && assets.ValueKind == JsonValueKind.Array)
            {
                var list = assets.EnumerateArray()
                    .Select(a => (Name: Str(a, "name"), Url: Str(a, "browser_download_url")))
                    .Where(a => a.Name is not null && a.Url is not null && a.Url.StartsWith("https://github.com/", StringComparison.Ordinal))
                    .ToList();
                var installer = list.FirstOrDefault(a => a.Name!.EndsWith(installerSuffix, StringComparison.OrdinalIgnoreCase));
                if (installer.Name is not null)
                {
                    (name, url) = (installer.Name, installer.Url);
                    checksum = list.FirstOrDefault(a => string.Equals(a.Name, installer.Name + ".sha256", StringComparison.OrdinalIgnoreCase)).Url;
                }
            }
            return new AppRelease(version, page, url, name, checksum);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>"v0.2.0" → "0.2.0"; null si no es una versión.</summary>
    public static string? NormalizeVersion(string tag)
    {
        var v = tag.Trim().TrimStart('v', 'V');
        var plus = v.IndexOfAny(['+', '-']);
        if (plus >= 0)
            v = v[..plus];
        return System.Version.TryParse(v, out _) ? v : null;
    }

    /// <summary>true si <paramref name="latest"/> es posterior a <paramref name="current"/>.</summary>
    public static bool IsNewer(string latest, string current) =>
        NormalizeVersion(latest) is { } l && NormalizeVersion(current) is { } c
        && System.Version.Parse(Pad(l)) > System.Version.Parse(Pad(c));

    /// <summary>Primer valor hexadecimal de 64 caracteres de un archivo ".sha256" (formato "hash  nombre").</summary>
    public static string? ParseChecksum(string text)
    {
        var first = text.Split((char[])[' ', '\t', '\r', '\n', '*'], StringSplitOptions.RemoveEmptyEntries).FirstOrDefault();
        return first is { Length: 64 } && first.All(Uri.IsHexDigit) ? first.ToLowerInvariant() : null;
    }

    private static string Pad(string v) => v.Count(c => c == '.') switch { 0 => v + ".0.0", 1 => v + ".0", _ => v };

    private static string? Str(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static bool Bool(JsonElement e, string name) =>
        e.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.True;
}
