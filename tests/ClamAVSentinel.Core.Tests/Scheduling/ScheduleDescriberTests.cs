using System.Globalization;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scheduling;

public class ScheduleDescriberTests
{
    [Theory]
    [InlineData("es", ScheduleFrequency.Daily, DayOfWeek.Monday, 1, "21:00", "Diario a las 21:00")]
    [InlineData("es", ScheduleFrequency.Weekly, DayOfWeek.Friday, 1, "09:30", "Cada viernes a las 09:30")]
    [InlineData("es", ScheduleFrequency.Monthly, DayOfWeek.Monday, 15, "08:00", "El día 15 de cada mes a las 08:00")]
    [InlineData("es", ScheduleFrequency.Monthly, DayOfWeek.Monday, 31, "08:00", "El día 31 de cada mes (o el último) a las 08:00")]
    [InlineData("es", ScheduleFrequency.Monthly, DayOfWeek.Monday, 29, "08:00", "El día 29 de cada mes (o el último) a las 08:00")]
    [InlineData("en-US", ScheduleFrequency.Daily, DayOfWeek.Monday, 1, "21:00", "Daily at 21:00")]
    [InlineData("en-US", ScheduleFrequency.Weekly, DayOfWeek.Friday, 1, "09:30", "Every Friday at 09:30")]
    [InlineData("en-US", ScheduleFrequency.Monthly, DayOfWeek.Monday, 15, "08:00", "On day 15 of every month at 08:00")]
    [InlineData("en-US", ScheduleFrequency.Monthly, DayOfWeek.Monday, 31, "08:00", "On day 31 of every month (or the last day) at 08:00")]
    public void Describe_IsLocalized(string culture, ScheduleFrequency frequency, DayOfWeek day, int dayOfMonth, string time, string expected)
    {
        var s = new ScheduledScanSettings
        {
            Frequency = frequency,
            DayOfWeek = day,
            DayOfMonth = dayOfMonth,
            Time = TimeOnly.Parse(time, CultureInfo.InvariantCulture),
        };

        Assert.Equal(expected, ScheduleDescriber.Describe(s, CultureInfo.GetCultureInfo(culture)));
    }
}
