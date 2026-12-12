using System.Globalization;

namespace ClamAVSentinel.Core.Localization;

/// <summary>Decide el idioma de la interfaz a partir del ajuste y del idioma del sistema.</summary>
public static class LanguageResolver
{
    public const string Spanish = "es";
    public const string English = "en";

    public static IReadOnlyList<string> Supported { get; } = [Spanish, English];

    /// <summary>
    /// Ajuste "es"/"en" (o variantes como "es-EC") manda; "" o un idioma no soportado sigue al sistema; si el
    /// sistema no está en español ni inglés se usa inglés, que es el idioma más probable de entender.
    /// </summary>
    public static string Resolve(string? setting, CultureInfo osCulture)
    {
        ArgumentNullException.ThrowIfNull(osCulture);
        return Match(setting) ?? Match(osCulture.Name) ?? English;
    }

    /// <summary>
    /// Igual que <see cref="Resolve(string?, CultureInfo)"/> con el idioma de pantalla del usuario. Llamarlo antes de
    /// cambiar CurrentUICulture: InstalledUICulture daría el idioma de instalación, no el elegido por el usuario.
    /// </summary>
    public static string Resolve(string? setting) => Resolve(setting, CultureInfo.CurrentUICulture);

    public static CultureInfo ToCulture(string language) => CultureInfo.GetCultureInfo(language);

    private static string? Match(string? name)
    {
        if (string.IsNullOrWhiteSpace(name))
            return null;
        var prefix = name.Split('-', '_')[0];
        return Supported.FirstOrDefault(l => string.Equals(l, prefix, StringComparison.OrdinalIgnoreCase));
    }
}
