using System.Globalization;
using System.Resources;

namespace ClamAVSentinel.Core.Localization;

/// <summary>
/// Acceso a Strings.resx (español, neutro) y Strings.en.resx. Escrito a mano porque no hay diseñador de VS; las
/// propiedades cubren lo más usado y <see cref="Get"/> sirve para el resto.
/// </summary>
public static class Strings
{
    private static readonly ResourceManager Manager =
        new("ClamAVSentinel.Core.Localization.Strings", typeof(Strings).Assembly);

    /// <summary>Cultura de la interfaz; nula = <see cref="CultureInfo.CurrentUICulture"/>.</summary>
    public static CultureInfo? Culture { get; set; }

    public static ResourceManager ResourceManager => Manager;

    /// <summary>Devuelve el texto o la propia clave entre corchetes si falta, para que se note sin romper la app.</summary>
    public static string Get(string key, CultureInfo? culture = null) =>
        Manager.GetString(key, culture ?? Culture) ?? $"[{key}]";

    public static string Format(string key, params object?[] args)
    {
        var culture = Culture ?? CultureInfo.CurrentUICulture;
        return string.Format(culture, Get(key, culture), args);
    }

    public static string ScanResultClean => Get(nameof(ScanResultClean));

    public static string ScanResultThreats => Get(nameof(ScanResultThreats));

    public static string ScanResultCancelled => Get(nameof(ScanResultCancelled));

    public static string ScanResultError => Get(nameof(ScanResultError));

    public static string ScanResultSkippedSize => Get(nameof(ScanResultSkippedSize));

    public static string ScanResultSkippedExcluded => Get(nameof(ScanResultSkippedExcluded));

    public static string ScanTypeQuick => Get(nameof(ScanTypeQuick));

    public static string ScanTypeFull => Get(nameof(ScanTypeFull));

    public static string ScanTypeCustom => Get(nameof(ScanTypeCustom));

    public static string HistoryOpScan => Get(nameof(HistoryOpScan));

    public static string HistoryOpQuarantine => Get(nameof(HistoryOpQuarantine));

    public static string HistoryOpRestore => Get(nameof(HistoryOpRestore));

    public static string HistoryOpDelete => Get(nameof(HistoryOpDelete));

    public static string HistoryOpUpdate => Get(nameof(HistoryOpUpdate));
}
