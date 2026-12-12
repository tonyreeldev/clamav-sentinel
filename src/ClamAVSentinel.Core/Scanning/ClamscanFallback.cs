using System.Globalization;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scanning;

public enum ClamscanLineKind
{
    Other,
    Found,
    Error,
}

/// <summary>Línea de salida de clamscan interpretada.</summary>
/// <param name="Text">Firma (Found) o mensaje (Error); la línea completa si es Other.</param>
public readonly record struct ClamscanLine(ClamscanLineKind Kind, string Path, string Text);

/// <summary>Plan B sin clamd: argumentos de clamscan e interpretación de su salida (funciones puras).</summary>
public static class ClamscanFallback
{
    // clamscan, como clamd, no acepta límites de 4 GB o más.
    private const int MaxLimitMb = 4000;

    /// <summary>Códigos de salida de clamscan.</summary>
    public const int ExitClean = 0;

    public const int ExitFound = 1;

    public const int ExitError = 2;

    public static IReadOnlyList<string> BuildArguments(string fileListPath, AppSettings settings, string? databaseDirectory)
    {
        var args = new List<string>
        {
            "--file-list=" + fileListPath,
            "--no-summary",
            "--infected",
            "--detect-pua=" + YesNo(settings.DetectPua),
            "--heuristic-alerts=" + YesNo(settings.HeuristicAlerts),
            "--scan-archive=" + YesNo(settings.ScanArchives),
            "--max-filesize=" + Limit(settings.MaxFileSizeMb),
            "--max-scansize=" + Limit(settings.MaxScanSizeMb),
            // Lo que supera los límites se informa (Heuristics.Limits.Exceeded) y no pasa por limpio.
            "--alert-exceeds-max=yes",
        };
        if (!string.IsNullOrWhiteSpace(databaseDirectory))
        {
            args.Add("--database=" + databaseDirectory);
        }
        return args;
    }

    /// <summary>
    /// Interpreta "&lt;ruta&gt;: &lt;firma&gt; FOUND" y "&lt;ruta&gt;: &lt;mensaje&gt; ERROR". Las rutas pueden contener ": ";
    /// si se pasa <paramref name="isKnownPath"/> (las rutas de la lista) se elige el corte que da una ruta conocida.
    /// </summary>
    public static ClamscanLine ParseLine(string line, Func<string, bool>? isKnownPath = null)
    {
        var trimmed = (line ?? string.Empty).TrimEnd('\r', '\n', ' ');
        if (trimmed.EndsWith(" FOUND", StringComparison.Ordinal))
        {
            var body = trimmed[..^" FOUND".Length];
            // Sin ruta conocida: la firma no tiene ": ", así que vale el último separador.
            var sep = FindSeparator(body, isKnownPath) ?? body.LastIndexOf(": ", StringComparison.Ordinal);
            if (sep > 0)
            {
                var sig = body[(sep + 2)..].Trim();
                if (sig.Length > 0)
                {
                    return new ClamscanLine(ClamscanLineKind.Found, body[..sep], sig);
                }
            }
        }
        else if (trimmed.EndsWith(" ERROR", StringComparison.Ordinal))
        {
            var body = trimmed[..^" ERROR".Length];
            // El mensaje sí puede tener ": "; sin ruta conocida se corta en el primero.
            var sep = FindSeparator(body, isKnownPath) ?? body.IndexOf(": ", StringComparison.Ordinal);
            if (sep > 0)
            {
                return new ClamscanLine(ClamscanLineKind.Error, body[..sep], body[(sep + 2)..].Trim());
            }
            return new ClamscanLine(ClamscanLineKind.Error, string.Empty, body.Trim());
        }
        else if (trimmed.StartsWith("ERROR:", StringComparison.Ordinal))
        {
            // Error general (p. ej. no se pudo cargar la base de firmas).
            return new ClamscanLine(ClamscanLineKind.Error, string.Empty, trimmed["ERROR:".Length..].Trim());
        }
        return new ClamscanLine(ClamscanLineKind.Other, string.Empty, trimmed);
    }

    /// <summary>true si la firma es un límite superado (cuenta como omitido por tamaño, no como amenaza).</summary>
    public static bool IsLimitsExceeded(string signature) =>
        signature.StartsWith(ClamdReplyParser.LimitsPrefix, StringComparison.Ordinal);

    private static int? FindSeparator(string body, Func<string, bool>? isKnownPath)
    {
        if (isKnownPath is null)
        {
            return null;
        }
        for (var i = body.IndexOf(": ", StringComparison.Ordinal); i > 0; i = body.IndexOf(": ", i + 1, StringComparison.Ordinal))
        {
            if (isKnownPath(body[..i]))
            {
                return i;
            }
        }
        return null;
    }

    private static string Limit(int mb) => Math.Clamp(mb, 1, MaxLimitMb).ToString(CultureInfo.InvariantCulture) + "M";

    private static string YesNo(bool value) => value ? "yes" : "no";
}
