using System.Globalization;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scheduling;

public class ScheduleDefaultsTests
{
    [Theory]
    // Semana del 7 al 13 de junio de 2027: cada día propone ese mismo día (la v1.0.11 proponía el siguiente).
    [InlineData("2027-06-07T10:10", DayOfWeek.Monday)]
    [InlineData("2027-06-08T10:10", DayOfWeek.Tuesday)]
    [InlineData("2027-06-09T10:10", DayOfWeek.Wednesday)]
    [InlineData("2027-06-10T10:10", DayOfWeek.Thursday)]
    [InlineData("2027-06-11T10:10", DayOfWeek.Friday)]
    [InlineData("2027-06-12T10:10", DayOfWeek.Saturday)]
    [InlineData("2027-06-13T10:10", DayOfWeek.Sunday)]
    public void NewFor_ProposesTodayAsDayOfWeek(string localNow, DayOfWeek expected)
    {
        var now = DateTime.Parse(localNow, CultureInfo.InvariantCulture);

        var s = ScheduleDefaults.NewFor(now);

        Assert.Equal(expected, s.DayOfWeek);
        Assert.Equal(now.Day, s.DayOfMonth);
    }

    [Theory]
    [InlineData("2027-06-11T10:00", "10:30")]
    [InlineData("2027-06-11T10:10", "10:30")]
    [InlineData("2027-06-11T10:29:59", "10:30")]
    [InlineData("2027-06-11T10:30", "11:00")]
    [InlineData("2027-06-11T10:59:59", "11:00")]
    [InlineData("2027-06-11T23:29", "23:30")]
    [InlineData("2027-06-11T23:45", "00:00")]
    public void NewFor_ProposesNextRoundHalfHour(string localNow, string expected)
    {
        var s = ScheduleDefaults.NewFor(DateTime.Parse(localNow, CultureInfo.InvariantCulture));

        Assert.Equal(TimeOnly.Parse(expected, CultureInfo.InvariantCulture), s.Time);
    }

    [Fact]
    public void NewFor_IsANewValidEnabledSchedule()
    {
        var a = ScheduleDefaults.NewFor(new DateTime(2027, 1, 31, 8, 0, 0));
        var b = ScheduleDefaults.NewFor(new DateTime(2027, 1, 31, 8, 0, 0));

        Assert.True(a.Enabled);
        Assert.True(a.IsValid);
        Assert.Equal(31, a.DayOfMonth);
        Assert.NotEqual(a.Id, b.Id);
    }

    [Fact]
    public void NewFor_Weekly_FirstRunIsTodayIfTheTimeIsStillAhead()
    {
        // Viernes 10:10 → semanal propuesto el viernes a las 10:30: corre hoy, no dentro de 7 días.
        var zone = TimeZoneInfo.CreateCustomTimeZone("Prueba-05", TimeSpan.FromHours(-5), "Prueba-05", "Prueba-05");
        var local = new DateTime(2027, 6, 11, 10, 10, 0);
        var s = ScheduleDefaults.NewFor(local) with { Frequency = ScheduleFrequency.Weekly };

        var next = NextRunCalculator.Next(s, new DateTimeOffset(local, TimeSpan.FromHours(-5)), zone);

        Assert.Equal(new DateTimeOffset(2027, 6, 11, 10, 30, 0, TimeSpan.FromHours(-5)), next);
    }
}
