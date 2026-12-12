using System.Globalization;
using System.Text;

namespace ClamAVSentinel.Core.Engine.Signatures;

/// <summary>Datos de una base de firmas (main, daily o bytecode) leídos de su cabecera.</summary>
public sealed record SignatureDatabase(
    string Name,
    string FilePath,
    int Version,
    long SignatureCount,
    DateTimeOffset? BuildDate,
    int FunctionalityLevel,
    long FileSize);

/// <summary>Estado de las firmas en la carpeta de bases de datos.</summary>
public sealed partial record SignatureInfo(IReadOnlyList<SignatureDatabase> Databases)
{
    public const int HeaderSize = 512;

    public static readonly IReadOnlyList<string> DatabaseNames = ["main", "daily", "bytecode"];

    /// <summary>Hay firmas utilizables (main o daily); sin ellas clamd no arranca.</summary>
    public bool HasSignatures => Databases.Any(d => d.Name is "main" or "daily");

    public SignatureDatabase? Get(string name) => Databases.FirstOrDefault(d => d.Name == name);

    /// <summary>Lee las cabeceras de main/daily/bytecode (.cvd o .cld). Lo ilegible se omite.</summary>
    public static SignatureInfo Read(string databaseDirectory)
    {
        var result = new List<SignatureDatabase>();
        foreach (var name in DatabaseNames)
        {
            SignatureDatabase? best = null;
            // .cld es la versión ya actualizada por parches; .cvd la descarga completa. Gana la de mayor versión.
            foreach (var ext in new[] { ".cld", ".cvd" })
            {
                var file = Path.Combine(databaseDirectory, name + ext);
                if (TryReadFile(name, file) is { } db && (best is null || db.Version > best.Version))
                {
                    best = db;
                }
            }
            if (best is not null)
            {
                result.Add(best);
            }
        }
        return new SignatureInfo(result);
    }

    private static SignatureDatabase? TryReadFile(string name, string file)
    {
        try
        {
            var info = new FileInfo(file);
            if (!info.Exists)
            {
                return null;
            }
            var header = new byte[HeaderSize];
            int read;
            using (var stream = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
            {
                read = stream.ReadAtLeast(header, HeaderSize, throwOnEndOfStream: false);
            }
            return ParseHeader(name, file, header.AsSpan(0, read), info.Length);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // freshclam puede estar reemplazando el archivo justo ahora.
            return null;
        }
    }

    /// <summary>
    /// Interpreta "ClamAV-VDB:&lt;fecha&gt;:&lt;versión&gt;:&lt;firmas&gt;:&lt;nivel&gt;:&lt;md5&gt;:&lt;dsig&gt;:&lt;builder&gt;:&lt;stime&gt;".
    /// Devuelve null si no es una cabecera válida.
    /// </summary>
    public static SignatureDatabase? ParseHeader(string name, string filePath, ReadOnlySpan<byte> header, long fileSize)
    {
        var text = Encoding.ASCII.GetString(header.Length > HeaderSize ? header[..HeaderSize] : header)
            .TrimEnd(' ', '\0', '\r', '\n');
        if (!text.StartsWith("ClamAV-VDB:", StringComparison.Ordinal))
        {
            return null;
        }
        var parts = text.Split(':').ToList();
        // sigtool escribe la hora como "HH-MM", pero se toleran cabeceras con "HH:MM" (reunir los dos trozos).
        if (parts.Count > 2 && HourTail().IsMatch(parts[1]) && MinuteHead().IsMatch(parts[2]))
        {
            parts[1] += ":" + parts[2];
            parts.RemoveAt(2);
        }
        if (parts.Count < 5
            || !int.TryParse(parts[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out var version)
            || !long.TryParse(parts[3], NumberStyles.Integer, CultureInfo.InvariantCulture, out var signatures))
        {
            return null;
        }
        _ = int.TryParse(parts[4], NumberStyles.Integer, CultureInfo.InvariantCulture, out var level);

        // La fecha de texto (p. ej. "05 Dec 2026 07:29 -0500") puede venir en formatos viejos; si falla se usa stime.
        var buildDate = ParseBuildTime(parts[1]);
        if (buildDate is null && parts.Count >= 9
            && long.TryParse(parts[^1].Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out var stime)
            && stime > 0)
        {
            buildDate = DateTimeOffset.FromUnixTimeSeconds(stime);
        }

        return new SignatureDatabase(name, filePath, version, signatures, buildDate, level, fileSize);
    }

    internal static DateTimeOffset? ParseBuildTime(string value)
    {
        var s = string.Join(' ', value.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (s.Length == 0)
        {
            return null;
        }

        // "-0500" → "-05:00" para que lo entienda el formato zzz.
        var lastSpace = s.LastIndexOf(' ');
        if (lastSpace > 0)
        {
            var zone = s[(lastSpace + 1)..];
            if (zone.Length == 5 && zone[0] is '+' or '-' && zone.Skip(1).All(char.IsAsciiDigit))
            {
                s = s[..(lastSpace + 1)] + zone[..3] + ":" + zone[3..];
            }
        }

        string[] formats =
        [
            "dd MMM yyyy HH-mm zzz",
            "d MMM yyyy HH-mm zzz",
            "dd MMM yyyy HH:mm zzz",
            "d MMM yyyy HH:mm zzz",
            "dd MMM yyyy HH:mm:ss zzz",
            "d MMM yyyy HH:mm:ss zzz",
            "dd MMM yyyy HH:mm",
            "d MMM yyyy HH:mm",
        ];
        if (DateTimeOffset.TryParseExact(s, formats, CultureInfo.InvariantCulture,
                DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var exact))
        {
            return exact;
        }
        return DateTimeOffset.TryParse(s, CultureInfo.InvariantCulture,
            DateTimeStyles.AllowWhiteSpaces | DateTimeStyles.AssumeUniversal, out var loose)
            ? loose
            : null;
    }

    [System.Text.RegularExpressions.GeneratedRegex(@"\s\d{1,2}$")]
    private static partial System.Text.RegularExpressions.Regex HourTail();

    [System.Text.RegularExpressions.GeneratedRegex(@"^\d{2}(\s|$)")]
    private static partial System.Text.RegularExpressions.Regex MinuteHead();
}
