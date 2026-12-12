using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// Genera el plist del LaunchAgent de un análisis programado (función pura). La etiqueta es
/// <c>com.tonyreel.clamavsentinel.scan.&lt;id&gt;</c> y el archivo lleva el mismo nombre con <c>.plist</c>.
/// </summary>
/// <remarks>
/// launchd usa <c>StartCalendarInterval</c> con hora local; si el Mac estaba dormido, corre al despertar (un solo
/// evento aunque se hayan perdido varios). Weekday: 0 = domingo, igual que <see cref="DayOfWeek"/>.
/// <para>
/// Mensual con día 29-31: launchd no tiene "último día del mes" y un <c>Day</c> que el mes no tiene simplemente no
/// corre. Se usa un arreglo de intervalos: <c>{Day=d}</c> más <c>{Month=m, Day=último día}</c> para cada mes que en un
/// año normal no tiene ese día (febrero = 28). Limitación aceptada: en años bisiestos febrero corre el 28 (un día
/// antes del último real) y, si el día elegido es 29, también el 29. El modo <c>--scheduled</c> lee los ajustes al
/// correr, así que una corrida de más solo repite el análisis.
/// </para>
/// </remarks>
public static class LaunchAgentPlist
{
    public const string LabelPrefix = "com.tonyreel.clamavsentinel.scan.";

    public static string Label(Guid id) => LabelPrefix + id.ToString("D", CultureInfo.InvariantCulture);

    public static string FileName(Guid id) => Label(id) + ".plist";

    /// <summary>Plist XML en UTF-8.</summary>
    /// <exception cref="ArgumentException">Ruta no absoluta de Unix.</exception>
    public static string Generate(ScheduledScanSettings schedule, string exePath)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        if (exePath[0] != '/' || exePath.Contains('\0', StringComparison.Ordinal))
        {
            throw new ArgumentException($"Ruta de ejecutable inválida para launchd: '{exePath}'.", nameof(exePath));
        }

        var dict = new XElement("dict",
            Key("Label"), String(Label(schedule.Id)),
            Key("ProgramArguments"),
            new XElement("array",
                String(exePath),
                String("--scheduled"),
                String(schedule.Id.ToString("D", CultureInfo.InvariantCulture))),
            Key("StartCalendarInterval"), CalendarInterval(schedule),
            Key("RunAtLoad"), new XElement("false"));

        var doc = new XDocument(
            new XDeclaration("1.0", "UTF-8", null),
            new XDocumentType("plist", "-//Apple//DTD PLIST 1.0//EN", "http://www.apple.com/DTDs/PropertyList-1.0.dtd", null),
            new XElement("plist", new XAttribute("version", "1.0"), dict));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "\t",
            NewLineChars = "\n",
            Encoding = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false),
        };
        using var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, settings))
        {
            doc.Save(writer);
        }
        return Encoding.UTF8.GetString(stream.ToArray()) + "\n";
    }

    private static XElement CalendarInterval(ScheduledScanSettings schedule)
    {
        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
                return Interval(schedule.Time);

            case ScheduleFrequency.Weekly:
                return Interval(schedule.Time, ("Weekday", (int)schedule.DayOfWeek));

            case ScheduleFrequency.Monthly:
                var day = Math.Clamp(schedule.DayOfMonth, 1, 31);
                var shortMonths = Enumerable.Range(1, 12).Where(m => DateTime.DaysInMonth(2026, m) < day).ToList();
                if (shortMonths.Count == 0)
                {
                    return Interval(schedule.Time, ("Day", day));
                }
                return new XElement("array",
                    Interval(schedule.Time, ("Day", day)),
                    shortMonths.Select(m => Interval(schedule.Time, ("Month", m), ("Day", DateTime.DaysInMonth(2026, m)))));

            default:
                throw new ArgumentOutOfRangeException(nameof(schedule), schedule.Frequency, null);
        }
    }

    private static XElement Interval(TimeOnly time, params (string Key, int Value)[] extra)
    {
        var dict = new XElement("dict");
        foreach (var (key, value) in extra)
        {
            dict.Add(Key(key), Integer(value));
        }
        dict.Add(Key("Hour"), Integer(time.Hour), Key("Minute"), Integer(time.Minute));
        return dict;
    }

    private static XElement Key(string name) => new("key", name);

    private static XElement String(string value) => new("string", value);

    private static XElement Integer(int value) => new("integer", value.ToString(CultureInfo.InvariantCulture));
}
