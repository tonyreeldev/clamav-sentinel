using System.Text;
using System.Text.RegularExpressions;

namespace ClamAVSentinel.Core.Exclusions;

/// <summary>Estilo de rutas: separa la lógica del SO anfitrión para poder probar rutas de Windows en macOS y viceversa.</summary>
public enum PathStyle
{
    Windows,
    Unix,
}

/// <summary>Claves de error de <see cref="ExclusionMatcher.TryValidate(string, out string?)"/>; la UI las traduce.</summary>
public static class ExclusionValidationErrors
{
    public const string Empty = "Exclusion.Empty";
    public const string InvalidCharacters = "Exclusion.InvalidCharacters";
    public const string MatchesEverything = "Exclusion.MatchesEverything";
}

/// <summary>
/// Decide si una ruta queda excluida. Los patrones se compilan una sola vez en una expresión regular combinada,
/// así la consulta por archivo es barata incluso en un escaneo completo del disco.
/// </summary>
/// <remarks>
/// Formato interno: separador '/', sin separador final, raíz "C:" o "//servidor/recurso" en Windows y "" en Unix.
/// Un patrón con raíz excluye esa carpeta y todo lo que contiene (límite de carpeta); uno sin raíz
/// (por ejemplo <c>*.vhdx</c> o <c>node_modules</c>) aplica a cualquier nivel.
/// </remarks>
public sealed class ExclusionMatcher
{
    private readonly Regex? _regex;

    public ExclusionMatcher(
        IEnumerable<string> patterns,
        IEnumerable<string>? alwaysExcluded = null,
        bool? caseSensitive = null,
        PathStyle? pathStyle = null)
    {
        ArgumentNullException.ThrowIfNull(patterns);
        PathStyle = pathStyle ?? HostPathStyle;
        // Linux distingue mayúsculas; Windows y macOS (APFS por defecto) no.
        CaseSensitive = caseSensitive ?? OperatingSystem.IsLinux();

        var alternatives = new List<string>();
        foreach (var pattern in patterns.Concat(alwaysExcluded ?? []))
        {
            if (string.IsNullOrWhiteSpace(pattern))
                continue;
            alternatives.Add(BuildRegex(pattern.Trim(), PathStyle));
        }

        PatternCount = alternatives.Count;
        if (alternatives.Count == 0)
            return;

        var options = RegexOptions.CultureInvariant | RegexOptions.Compiled;
        if (!CaseSensitive)
            options |= RegexOptions.IgnoreCase;
        _regex = new Regex(string.Join('|', alternatives.Select(a => "(?:" + a + ")")), options);
    }

    public static PathStyle HostPathStyle => OperatingSystem.IsWindows() ? PathStyle.Windows : PathStyle.Unix;

    public PathStyle PathStyle { get; }

    public bool CaseSensitive { get; }

    /// <summary>Patrones efectivos (sin vacíos).</summary>
    public int PatternCount { get; }

    /// <summary>Indica si un archivo o carpeta está excluido (directamente o por estar dentro de una carpeta excluida).</summary>
    public bool IsExcluded(string path)
    {
        if (_regex is null || string.IsNullOrWhiteSpace(path))
            return false;
        return _regex.IsMatch(NormalizePath(path, PathStyle));
    }

    /// <summary>
    /// Indica si una carpeta está excluida; si lo está, todo su contenido también, así el recorrido puede saltarse
    /// el subárbol entero sin preguntar por cada archivo.
    /// </summary>
    public bool IsDirectoryExcluded(string dir) => IsExcluded(dir);

    public static bool TryValidate(string pattern, out string? error) => TryValidate(pattern, HostPathStyle, out error);

    public static bool TryValidate(string pattern, PathStyle style, out string? error)
    {
        if (string.IsNullOrWhiteSpace(pattern))
        {
            error = ExclusionValidationErrors.Empty;
            return false;
        }

        var p = pattern.Trim();
        if (p.Contains('\0') || (style == PathStyle.Windows && HasInvalidWindowsChars(p)))
        {
            error = ExclusionValidationErrors.InvalidCharacters;
            return false;
        }

        // Un patrón hecho solo de comodines lo excluiría todo, y eso nunca es lo que se quiere.
        if (p.All(c => c is '*' or '?' or '/' || (style == PathStyle.Windows && c == '\\')))
        {
            error = ExclusionValidationErrors.MatchesEverything;
            return false;
        }

        try
        {
            _ = new Regex(BuildRegex(p, style), RegexOptions.CultureInvariant);
        }
        catch (ArgumentException)
        {
            error = ExclusionValidationErrors.InvalidCharacters;
            return false;
        }

        error = null;
        return true;
    }

    /// <summary>Normaliza sin tocar el disco: separadores, "." y "..", separador final y prefijos \\?\.</summary>
    public static string NormalizePath(string path, PathStyle style)
    {
        var (root, segments, rooted) = Split(path.Trim(), style);
        var noDrive = style == PathStyle.Windows && rooted && root.Length == 0;
        if ((!rooted || noDrive) && style == HostPathStyle)
        {
            // Una ruta relativa de archivo se resuelve como lo haría Path.GetFullPath.
            (root, segments, rooted) = Split(Path.GetFullPath(path.Trim()), style);
        }

        return Join(root, segments);
    }

    private static string BuildRegex(string pattern, PathStyle style)
    {
        var (root, segments, rooted) = Split(pattern, style);
        var sb = new StringBuilder("^");

        if (rooted && style == PathStyle.Windows && root.Length == 0)
        {
            // "\carpeta" sin unidad: vale en cualquier unidad.
            sb.Append("[A-Za-z]:");
        }
        else if (rooted)
        {
            sb.Append(Regex.Escape(root));
        }
        else
        {
            // Sin raíz: vale en cualquier nivel, pero siempre empezando en un límite de segmento.
            sb.Append(".*");
        }

        foreach (var segment in segments)
        {
            if (segment == "**")
            {
                // Cero o más segmentos completos.
                sb.Append("(?:/[^/]*)*");
                continue;
            }

            sb.Append('/');
            AppendSegment(sb, segment);
        }

        // Límite de carpeta: la ruta misma o algo dentro de ella, nunca "foobar" para "foo".
        sb.Append("(?:/.*)?$");
        return sb.ToString();
    }

    private static void AppendSegment(StringBuilder sb, string segment)
    {
        for (var i = 0; i < segment.Length; i++)
        {
            var c = segment[i];
            switch (c)
            {
                case '*':
                    // "**" pegado a otros caracteres equivale a "*": no cruza separadores.
                    while (i + 1 < segment.Length && segment[i + 1] == '*')
                        i++;
                    sb.Append("[^/]*");
                    break;
                case '?':
                    sb.Append("[^/]");
                    break;
                default:
                    sb.Append(Regex.Escape(c.ToString()));
                    break;
            }
        }
    }

    private static (string Root, List<string> Segments, bool Rooted) Split(string path, PathStyle style)
    {
        string root;
        bool rooted;
        string rest;

        if (style == PathStyle.Windows)
        {
            var p = path.Replace('/', '\\');
            if (p.StartsWith(@"\\?\UNC\", StringComparison.OrdinalIgnoreCase))
                p = @"\\" + p[8..];
            else if (p.StartsWith(@"\\?\", StringComparison.Ordinal) || p.StartsWith(@"\\.\", StringComparison.Ordinal))
                p = p[4..];

            if (p.Length >= 2 && p[1] == ':' && char.IsAsciiLetter(p[0]))
            {
                root = char.ToUpperInvariant(p[0]) + ":";
                rest = p[2..];
                rooted = true;
            }
            else if (p.StartsWith(@"\\", StringComparison.Ordinal))
            {
                // UNC: servidor y recurso forman la raíz; ".." no puede salir de ella.
                var parts = p[2..].Split('\\', StringSplitOptions.RemoveEmptyEntries);
                var take = Math.Min(2, parts.Length);
                root = "//" + string.Join('/', parts.Take(take));
                rest = string.Join('\\', parts.Skip(take));
                rooted = true;
            }
            else if (p.StartsWith('\\'))
            {
                // "\carpeta": raíz de la unidad actual, desconocida aquí.
                root = "";
                rest = p;
                rooted = true;
            }
            else
            {
                root = "";
                rest = p;
                rooted = false;
            }

            return (root, Resolve(rest.Split('\\', StringSplitOptions.RemoveEmptyEntries)), rooted);
        }

        // En Unix la barra invertida es un carácter válido en un nombre, no un separador.
        rooted = path.StartsWith('/');
        return ("", Resolve(path.Split('/', StringSplitOptions.RemoveEmptyEntries)), rooted);
    }

    private static List<string> Resolve(IEnumerable<string> parts)
    {
        var result = new List<string>();
        foreach (var part in parts)
        {
            if (part == ".")
                continue;
            if (part == "..")
            {
                // Por encima de la raíz no hay nada: se ignora como hace GetFullPath.
                if (result.Count > 0 && result[^1] != "**")
                    result.RemoveAt(result.Count - 1);
                continue;
            }

            // "**/**" es lo mismo que "**".
            if (part == "**" && result.Count > 0 && result[^1] == "**")
                continue;
            result.Add(part);
        }

        return result;
    }

    private static string Join(string root, List<string> segments)
    {
        var sb = new StringBuilder(root);
        foreach (var segment in segments)
            sb.Append('/').Append(segment);
        return sb.ToString();
    }

    private static bool HasInvalidWindowsChars(string p)
    {
        foreach (var c in p)
        {
            if (c < 32 || c is '<' or '>' or '|' or '"')
                return true;
        }

        // ":" solo vale tras la letra de unidad (o en el prefijo \\?\).
        var start = p.StartsWith(@"\\?\", StringComparison.Ordinal) ? 4 : 0;
        for (var i = start; i < p.Length; i++)
        {
            if (p[i] == ':' && !(i == start + 1 && char.IsAsciiLetter(p[start])))
                return true;
        }

        return false;
    }
}
