namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>Resultado de escanear un archivo con clamd.</summary>
public abstract record ScanReply
{
    public sealed record Clean : ScanReply;

    public sealed record Infected(string Signature) : ScanReply;

    /// <summary>
    /// El archivo superó un límite (MaxFileSize, MaxScanSize…): NO está limpio ni es una infección real;
    /// se registra como "omitido por tamaño".
    /// </summary>
    public sealed record LimitsExceeded(string Signature) : ScanReply;

    public sealed record Error(string Message) : ScanReply;
}

/// <summary>Interpreta las respuestas de clamd al comando SCAN.</summary>
public static class ClamdReplyParser
{
    /// <summary>Prefijo de las "detecciones" que en realidad son límites superados (no son infecciones).</summary>
    public const string LimitsPrefix = "Heuristics.Limits.Exceeded";

    /// <summary>
    /// Interpreta "&lt;ruta&gt;: OK", "&lt;ruta&gt;: &lt;firma&gt; FOUND" o "&lt;ruta&gt;: &lt;mensaje&gt; ERROR".
    /// Si la respuesta trae varias líneas gana la peor (infección &gt; error &gt; límite &gt; limpio).
    /// </summary>
    /// <param name="scannedPath">Ruta enviada; si se conoce, se quita exacta (las rutas pueden contener ": ").</param>
    public static ScanReply Parse(string reply, string? scannedPath = null)
    {
        var lines = (reply ?? string.Empty)
            .Split(['\n', '\0'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length == 0)
        {
            return new ScanReply.Error("Respuesta vacía de clamd.");
        }
        if (lines.Length == 1)
        {
            return ParseLine(lines[0], scannedPath);
        }

        var results = lines.Select(l => ParseLine(l, scannedPath)).ToList();
        return results.OfType<ScanReply.Infected>().FirstOrDefault()
            ?? results.OfType<ScanReply.Error>().FirstOrDefault()
            ?? (ScanReply?)results.OfType<ScanReply.LimitsExceeded>().FirstOrDefault()
            ?? new ScanReply.Clean();
    }

    private static ScanReply ParseLine(string line, string? scannedPath)
    {
        if (line.EndsWith(" FOUND", StringComparison.Ordinal))
        {
            var body = line[..^" FOUND".Length];
            // La firma no contiene ": ", así que el último separador marca el final de la ruta.
            var sep = body.LastIndexOf(": ", StringComparison.Ordinal);
            var signature = (sep >= 0 ? body[(sep + 2)..] : body).Trim();
            if (signature.Length == 0)
            {
                return new ScanReply.Error(line);
            }
            return signature.StartsWith(LimitsPrefix, StringComparison.Ordinal)
                ? new ScanReply.LimitsExceeded(signature)
                : new ScanReply.Infected(signature);
        }

        if (line.EndsWith(" ERROR", StringComparison.Ordinal))
        {
            var body = line[..^" ERROR".Length];
            // El mensaje sí puede tener ": " (p. ej. "lstat() failed: …"); sin la ruta exacta se deja completo.
            var message = StripPath(body, scannedPath) ?? body;
            return new ScanReply.Error(message.Trim());
        }

        if (line.EndsWith(": OK", StringComparison.Ordinal) || line == "OK")
        {
            return new ScanReply.Clean();
        }

        // "UNKNOWN COMMAND", "COMMAND READ TIMED OUT", etc.
        return new ScanReply.Error(line);
    }

    private static string? StripPath(string body, string? scannedPath)
    {
        if (!string.IsNullOrEmpty(scannedPath)
            && body.StartsWith(scannedPath + ": ", StringComparison.Ordinal))
        {
            return body[(scannedPath.Length + 2)..];
        }
        return null;
    }
}
