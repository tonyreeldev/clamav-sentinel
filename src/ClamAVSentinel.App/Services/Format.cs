using System.Globalization;

namespace ClamAVSentinel.App.Services;

/// <summary>Formatos de la interfaz: fechas DD/MM/AAAA HH:mm en hora local y tamaños legibles (spec 6.1).</summary>
public static class Format
{
    public static string DateTime(DateTimeOffset value) =>
        value.ToLocalTime().ToString("dd/MM/yyyy HH:mm", CultureInfo.InvariantCulture);

    public static string Size(long bytes)
    {
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1)
        {
            size /= 1024;
            unit++;
        }
        return unit == 0 ? $"{bytes} B" : string.Create(CultureInfo.CurrentCulture, $"{size:0.#} {units[unit]}");
    }

    /// <summary>Duración corta: 42s, 3m 05s, 1h 12m.</summary>
    public static string Duration(TimeSpan t) =>
        t.TotalHours >= 1 ? $"{(int)t.TotalHours}h {t.Minutes:00}m"
        : t.TotalMinutes >= 1 ? $"{(int)t.TotalMinutes}m {t.Seconds:00}s"
        : $"{Math.Max(0, (int)t.TotalSeconds)}s";

    public static string Number(long value) => value.ToString("N0", CultureInfo.CurrentCulture);

    /// <summary>"9f8a…41c2": los extremos del hash bastan para reconocerlo; el completo va en el tooltip.</summary>
    public static string ShortHash(string hash) =>
        hash.Length <= 12 ? hash : $"{hash[..4]}…{hash[^4..]}";

    /// <summary>Recorta al medio para conservar la unidad y el nombre del archivo.</summary>
    public static string MiddleTrim(string text, int max)
    {
        if (text.Length <= max || max < 8)
            return text;
        var keep = (max - 1) / 2;
        return $"{text[..keep]}…{text[^(max - 1 - keep)..]}";
    }
}
