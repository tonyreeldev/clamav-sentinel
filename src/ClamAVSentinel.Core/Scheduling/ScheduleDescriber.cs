using System.Globalization;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scheduling;

/// <summary>Texto corto de un análisis programado para la interfaz ("Cada viernes a las 09:30").</summary>
public static class ScheduleDescriber
{
    /// <summary>
    /// Describe la frecuencia y la hora en el idioma de <paramref name="culture"/> (nula = el de la interfaz). Los
    /// días 29-31 avisan de que en meses más cortos se usa el último día.
    /// </summary>
    public static string Describe(ScheduledScanSettings s, CultureInfo? culture = null)
    {
        ArgumentNullException.ThrowIfNull(s);
        var time = s.Time.ToString("HH:mm", CultureInfo.InvariantCulture);
        return s.Frequency switch
        {
            ScheduleFrequency.Daily => Format(culture, "ScheduleDaily", time),
            ScheduleFrequency.Weekly => Format(culture, "ScheduleWeekly", DayName(s.DayOfWeek, culture), time),
            ScheduleFrequency.Monthly => Format(culture, s.DayOfMonth > 28 ? "ScheduleMonthlyOrLast" : "ScheduleMonthly", s.DayOfMonth, time),
            _ => throw new ArgumentOutOfRangeException(nameof(s), s.Frequency, "Frecuencia desconocida."),
        };
    }

    private static string DayName(DayOfWeek day, CultureInfo? culture) =>
        (culture ?? Strings.Culture ?? CultureInfo.CurrentUICulture).DateTimeFormat.GetDayName(day);

    private static string Format(CultureInfo? culture, string key, params object?[] args) =>
        culture is null
            ? Strings.Format(key, args)
            : string.Format(culture, Strings.Get(key, culture), args);
}
