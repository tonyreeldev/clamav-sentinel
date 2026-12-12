using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scheduling;

/// <summary>Valores que propone el formulario de "nuevo análisis programado".</summary>
public static class ScheduleDefaults
{
    /// <summary>
    /// Análisis nuevo con el día de la semana y el día del mes de HOY (corrige la v1.0.11, que usaba getDay(), con el
    /// domingo en 0, contra una lista que empezaba en lunes y proponía el día siguiente) y la hora en la siguiente
    /// media hora redonda (10:10 → 10:30; 10:30 → 11:00; 23:45 → 00:00).
    /// </summary>
    public static ScheduledScanSettings NewFor(DateTime localNow) => new()
    {
        DayOfWeek = localNow.DayOfWeek,
        DayOfMonth = localNow.Day,
        Time = NextHalfHour(TimeOnly.FromDateTime(localNow)),
    };

    private static TimeOnly NextHalfHour(TimeOnly time)
    {
        var minutes = (time.Hour * 60) + time.Minute;
        var next = ((minutes / 30) + 1) * 30;
        return new TimeOnly(next / 60 % 24, next % 60);
    }
}
