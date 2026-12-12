using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Scheduling;

/// <summary>
/// Calcula cuándo toca el próximo análisis programado (spec 5.2). Función pura: no lee el reloj ni la zona del
/// equipo, así se prueba con tablas. Corrige el "+7 días a ciegas" de la v1.0.11.
/// </summary>
public static class NextRunCalculator
{
    /// <summary>Días que se revisan como máximo; mensual necesita a lo sumo dos meses.</summary>
    private const int MaxDaysAhead = 400;

    /// <summary>
    /// Próxima ejecución estrictamente posterior a <paramref name="now"/>, con el desfase de
    /// <paramref name="zone"/> en esa fecha; null si el análisis está desactivado.
    /// </summary>
    /// <remarks>
    /// Si <paramref name="now"/> coincide exactamente con la hora programada se devuelve la siguiente. Mensual con un
    /// día que el mes no tiene (31 en abril, 29-31 en febrero) usa el último día de ese mes, sin saltarlo. Horario de
    /// verano: si la hora local no existe (adelanto) se usa la primera hora válida después; si existe dos veces
    /// (atraso) se usa la primera ocurrencia y la segunda no vuelve a ejecutar.
    /// </remarks>
    public static DateTimeOffset? Next(ScheduledScanSettings s, DateTimeOffset now, TimeZoneInfo zone)
    {
        ArgumentNullException.ThrowIfNull(s);
        ArgumentNullException.ThrowIfNull(zone);
        if (!s.Enabled)
            return null;

        var today = DateOnly.FromDateTime(TimeZoneInfo.ConvertTime(now, zone).DateTime);
        for (var i = 0; i < MaxDaysAhead; i++)
        {
            var date = today.AddDays(i);
            if (!Matches(s, date))
                continue;

            var run = Resolve(date.ToDateTime(s.Time, DateTimeKind.Unspecified), zone);
            if (run > now)
                return run;
        }

        // No se llega: cualquier frecuencia válida coincide al menos una vez cada dos meses.
        throw new InvalidOperationException("No se encontró la próxima ejecución del análisis programado.");
    }

    private static bool Matches(ScheduledScanSettings s, DateOnly date) => s.Frequency switch
    {
        ScheduleFrequency.Daily => true,
        ScheduleFrequency.Weekly => date.DayOfWeek == s.DayOfWeek,
        ScheduleFrequency.Monthly => date.Day == Math.Min(Math.Clamp(s.DayOfMonth, 1, 31), DateTime.DaysInMonth(date.Year, date.Month)),
        _ => throw new ArgumentOutOfRangeException(nameof(s), s.Frequency, "Frecuencia desconocida."),
    };

    /// <summary>Convierte una fecha y hora local de la zona en un instante, resolviendo los cambios de hora.</summary>
    private static DateTimeOffset Resolve(DateTime local, TimeZoneInfo zone)
    {
        if (zone.IsInvalidTime(local))
        {
            // Hueco del adelanto: se avanza minuto a minuto (desde el minuto entero siguiente) hasta la primera hora
            // que existe, que es justo el momento del cambio (p. ej. 02:30 → 03:00).
            var probe = new DateTime(local.Ticks - (local.Ticks % TimeSpan.TicksPerMinute), DateTimeKind.Unspecified);
            do
                probe = probe.AddMinutes(1);
            while (zone.IsInvalidTime(probe));
            local = probe;
        }

        if (zone.IsAmbiguousTime(local))
        {
            // Hora repetida del atraso: el desfase mayor da el instante más temprano (primera ocurrencia).
            var offset = zone.GetAmbiguousTimeOffsets(local).Max();
            return new DateTimeOffset(local, offset);
        }

        return new DateTimeOffset(local, zone.GetUtcOffset(local));
    }
}
