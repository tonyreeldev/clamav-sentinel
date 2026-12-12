using System.Globalization;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scheduling;

public class NextRunCalculatorTests
{
    /// <summary>Zona fija UTC-5 sin horario de verano: los casos generales no dependen de la zona del equipo.</summary>
    private static readonly TimeZoneInfo Fixed = TimeZoneInfo.CreateCustomTimeZone("Prueba-05", TimeSpan.FromHours(-5), "Prueba-05", "Prueba-05");

    private static DateTimeOffset At(string iso) => DateTimeOffset.Parse(iso, CultureInfo.InvariantCulture);

    private static ScheduledScanSettings Schedule(ScheduleFrequency frequency, string time, DayOfWeek day = DayOfWeek.Monday, int dayOfMonth = 1) => new()
    {
        Frequency = frequency,
        Time = TimeOnly.Parse(time, CultureInfo.InvariantCulture),
        DayOfWeek = day,
        DayOfMonth = dayOfMonth,
    };

    // 2027-06-11 es viernes.
    [Theory]
    // Diario: hoy antes de la hora, después y exactamente a la hora.
    [InlineData(ScheduleFrequency.Daily, "09:00", DayOfWeek.Monday, 1, "2027-06-10T08:00", "2027-06-10T09:00")]
    [InlineData(ScheduleFrequency.Daily, "09:00", DayOfWeek.Monday, 1, "2027-06-10T10:00", "2027-06-11T09:00")]
    [InlineData(ScheduleFrequency.Daily, "09:00", DayOfWeek.Monday, 1, "2027-06-10T09:00", "2027-06-11T09:00")]
    [InlineData(ScheduleFrequency.Daily, "09:00", DayOfWeek.Monday, 1, "2027-06-10T08:59:59.999", "2027-06-10T09:00")]
    [InlineData(ScheduleFrequency.Daily, "00:00", DayOfWeek.Monday, 1, "2027-12-31T23:30", "2028-01-01T00:00")]
    // Semanal: mismo día antes, después y a la hora; otro día de la semana (después y antes en la semana).
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Friday, 1, "2027-06-11T08:00", "2027-06-11T09:30")]
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Friday, 1, "2027-06-11T10:00", "2027-06-18T09:30")]
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Friday, 1, "2027-06-11T09:30", "2027-06-18T09:30")]
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Monday, 1, "2027-06-11T08:00", "2027-06-14T09:30")]
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Thursday, 1, "2027-06-11T08:00", "2027-06-17T09:30")]
    [InlineData(ScheduleFrequency.Weekly, "09:30", DayOfWeek.Saturday, 1, "2027-06-11T23:00", "2027-06-12T09:30")]
    // Mensual: 29, 30 y 31 en febrero normal (2027) → 28; en bisiesto (2028) → 29; abril → 30.
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 29, "2027-02-01T00:00", "2027-02-28T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 30, "2027-02-01T00:00", "2027-02-28T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2027-02-01T00:00", "2027-02-28T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 29, "2028-02-01T00:00", "2028-02-29T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 30, "2028-02-01T00:00", "2028-02-29T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2028-02-01T00:00", "2028-02-29T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 28, "2028-02-01T00:00", "2028-02-28T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2027-04-01T00:00", "2027-04-30T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 30, "2027-04-01T00:00", "2027-04-30T08:00")]
    // Mensual pasado el día de este mes: el del mes siguiente (con su propio último día).
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2027-04-30T10:00", "2027-05-31T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2027-01-31T08:00", "2027-02-28T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 31, "2027-02-28T09:00", "2027-03-31T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 15, "2027-06-15T08:00", "2027-07-15T08:00")]
    [InlineData(ScheduleFrequency.Monthly, "08:00", DayOfWeek.Monday, 15, "2027-12-20T00:00", "2028-01-15T08:00")]
    public void Next_FixedZone(ScheduleFrequency frequency, string time, DayOfWeek day, int dayOfMonth, string localNow, string expectedLocal)
    {
        var now = At(localNow + "-05:00");

        var next = NextRunCalculator.Next(Schedule(frequency, time, day, dayOfMonth), now, Fixed);

        Assert.Equal(At(expectedLocal + "-05:00"), next);
        Assert.Equal(TimeSpan.FromHours(-5), next!.Value.Offset);
    }

    [Theory]
    [InlineData(ScheduleFrequency.Daily)]
    [InlineData(ScheduleFrequency.Weekly)]
    [InlineData(ScheduleFrequency.Monthly)]
    public void Next_Disabled_IsNull(ScheduleFrequency frequency)
    {
        var s = Schedule(frequency, "09:00") with { Enabled = false };

        Assert.Null(NextRunCalculator.Next(s, At("2027-06-10T08:00-05:00"), Fixed));
    }

    [Fact]
    public void Next_NowInOtherOffset_IsConvertedToTheZone()
    {
        // 03:00 UTC del 1 de enero es el 31 de diciembre a las 22:00 en UTC-5: ya pasó la de las 21:00 de ese día.
        var next = NextRunCalculator.Next(Schedule(ScheduleFrequency.Daily, "21:00"), At("2027-01-01T03:00Z"), Fixed);

        Assert.Equal(At("2027-01-01T21:00-05:00"), next);
    }

    [Theory]
    // Nueva York 2027: adelanto el 14/03 a las 02:00 (02:30 no existe → 03:00 EDT).
    [InlineData("America/New_York", "02:30", "2027-03-14T00:00-05:00", "2027-03-14T03:00-04:00")]
    [InlineData("America/New_York", "02:00", "2027-03-14T00:00-05:00", "2027-03-14T03:00-04:00")]
    [InlineData("America/New_York", "02:30", "2027-03-14T03:10-04:00", "2027-03-15T02:30-04:00")]
    [InlineData("America/New_York", "02:30", "2027-03-13T12:00-05:00", "2027-03-14T03:00-04:00")]
    // Nueva York 2027: atraso el 07/11 (01:30 ocurre dos veces → la primera, aún en EDT).
    [InlineData("America/New_York", "01:30", "2027-11-07T00:00-04:00", "2027-11-07T01:30-04:00")]
    // Pasada la primera 01:30, la segunda (EST) no vuelve a ejecutar: el día siguiente.
    [InlineData("America/New_York", "01:30", "2027-11-07T01:45-04:00", "2027-11-08T01:30-05:00")]
    [InlineData("America/New_York", "01:30", "2027-11-07T01:10-05:00", "2027-11-08T01:30-05:00")]
    // El día del cambio con hora normal: el desfase es el de después del cambio.
    [InlineData("America/New_York", "09:00", "2027-03-14T00:00-05:00", "2027-03-14T09:00-04:00")]
    [InlineData("America/New_York", "09:00", "2027-11-07T00:00-04:00", "2027-11-07T09:00-05:00")]
    // Madrid 2027: adelanto el 28/03 a las 02:00 y atraso el 31/10 a las 03:00.
    [InlineData("Europe/Madrid", "02:30", "2027-03-28T00:00+01:00", "2027-03-28T03:00+02:00")]
    [InlineData("Europe/Madrid", "02:30", "2027-10-31T00:00+02:00", "2027-10-31T02:30+02:00")]
    [InlineData("Europe/Madrid", "02:30", "2027-10-31T02:45+02:00", "2027-11-01T02:30+01:00")]
    // Madrid desde la víspera: el domingo 28/03 a las 02:30 no existe → 03:00 de ese mismo domingo.
    [InlineData("Europe/Madrid", "02:30", "2027-03-27T12:00+01:00", "2027-03-28T03:00+02:00")]
    // Guayaquil: sin horario de verano, siempre UTC-5.
    [InlineData("America/Guayaquil", "21:00", "2027-03-14T22:00-05:00", "2027-03-15T21:00-05:00")]
    [InlineData("America/Guayaquil", "02:30", "2027-11-07T00:00-05:00", "2027-11-07T02:30-05:00")]
    public void Next_RealZones_DaylightSaving(string zoneId, string time, string now, string expected)
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById(zoneId);
        var s = Schedule(ScheduleFrequency.Daily, time);

        var next = NextRunCalculator.Next(s, At(now), zone);

        Assert.Equal(At(expected), next);
        Assert.Equal(At(expected).Offset, next!.Value.Offset);
    }

    [Fact]
    public void Next_IsAlwaysStrictlyAfterNow_AcrossAYear()
    {
        // Barrido de un año cada 7 h en una zona con horario de verano: nunca devuelve algo <= now.
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var schedules = new[]
        {
            Schedule(ScheduleFrequency.Daily, "02:30"),
            Schedule(ScheduleFrequency.Weekly, "01:30", DayOfWeek.Sunday),
            Schedule(ScheduleFrequency.Monthly, "23:59", dayOfMonth: 31),
        };

        for (var now = At("2027-01-01T00:00Z"); now < At("2028-01-01T00:00Z"); now = now.AddHours(7))
        {
            foreach (var s in schedules)
            {
                var next = NextRunCalculator.Next(s, now, zone);
                Assert.True(next > now, $"{s.Frequency} {now:o} → {next:o}");
                Assert.True(next - now <= TimeSpan.FromDays(62), $"{s.Frequency} {now:o} → {next:o}");
            }
        }
    }
}
