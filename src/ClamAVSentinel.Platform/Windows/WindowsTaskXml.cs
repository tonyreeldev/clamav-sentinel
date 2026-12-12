using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Genera el XML de Task Scheduler de un análisis programado (función pura: no toca el SO ni depende de él).
/// Esquema 1.4 (Windows 10+): batería permitida, "ejecutar si se perdió" (StartWhenAvailable), sin privilegios
/// elevados y solo con la sesión del usuario abierta (InteractiveToken), porque el análisis y la notificación
/// corren en su escritorio.
/// </summary>
/// <remarks>
/// Mensual con día 29-31: el disparador por días del mes no corre en los meses que no tienen ese día. Se agrega un
/// segundo disparador mensual de "último día del mes" (<c>&lt;Day&gt;Last&lt;/Day&gt;</c>, la forma XML de
/// <c>RunOnLastDayOfMonth</c>) solo para los meses en los que el día no existe en un año normal (febrero para 29-30;
/// febrero, abril, junio, septiembre y noviembre para 31). Así coincide con NextRunCalculator ("si el mes es más
/// corto, su último día"). En años bisiestos con día 29 los dos disparadores caen el 29 de febrero a la misma hora y
/// <c>MultipleInstancesPolicy=IgnoreNew</c> evita la segunda corrida.
/// </remarks>
public static class WindowsTaskXml
{
    /// <summary>Carpeta propia en el Programador de tareas; nada fuera de ella se lista ni se borra.</summary>
    public const string TaskFolder = @"\ClamAV Sentinel\";

    /// <summary>Límite de una corrida: un análisis completo de un disco grande puede tardar horas.</summary>
    public const string ExecutionTimeLimit = "PT12H";

    private static readonly XNamespace Ns = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    // Fecha fija y pasada: el XML no depende de "hoy" (pura) y la hora es local (sin zona = hora del equipo,
    // sigue el horario de verano).
    private static readonly DateOnly BoundaryDate = new(2026, 1, 1);

    private static readonly string[] MonthNames =
    [
        "January", "February", "March", "April", "May", "June",
        "July", "August", "September", "October", "November", "December",
    ];

    /// <summary>Nombre completo de la tarea: <c>\ClamAV Sentinel\&lt;id&gt;</c>.</summary>
    public static string TaskName(Guid id) => TaskFolder + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>Argumentos que recibe el ejecutable.</summary>
    public static string Arguments(Guid id) => "--scheduled " + id.ToString("D", CultureInfo.InvariantCulture);

    /// <summary>XML con declaración UTF-16 (lo que espera <c>schtasks /create /xml</c>); guardarlo con <see cref="Encoding.Unicode"/>.</summary>
    /// <exception cref="ArgumentException">Ruta no absoluta de Windows o con comillas.</exception>
    public static string Generate(ScheduledScanSettings schedule, string exePath)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        ValidateExePath(exePath);

        var task = new XElement(Ns + "Task",
            new XAttribute("version", "1.4"),
            new XElement(Ns + "RegistrationInfo",
                new XElement(Ns + "Author", "ClamAV Sentinel"),
                new XElement(Ns + "Description", "ClamAV Sentinel: análisis programado " + schedule.Id.ToString("D", CultureInfo.InvariantCulture)),
                new XElement(Ns + "URI", TaskName(schedule.Id))),
            new XElement(Ns + "Triggers", Triggers(schedule)),
            new XElement(Ns + "Principals",
                new XElement(Ns + "Principal",
                    new XAttribute("id", "Author"),
                    new XElement(Ns + "LogonType", "InteractiveToken"),
                    new XElement(Ns + "RunLevel", "LeastPrivilege"))),
            new XElement(Ns + "Settings",
                new XElement(Ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(Ns + "DisallowStartIfOnBatteries", "false"),
                new XElement(Ns + "StopIfGoingOnBatteries", "false"),
                new XElement(Ns + "AllowHardTerminate", "true"),
                new XElement(Ns + "StartWhenAvailable", "true"),
                new XElement(Ns + "RunOnlyIfNetworkAvailable", "false"),
                new XElement(Ns + "IdleSettings",
                    new XElement(Ns + "StopOnIdleEnd", "false"),
                    new XElement(Ns + "RestartOnIdle", "false")),
                new XElement(Ns + "AllowStartOnDemand", "true"),
                new XElement(Ns + "Enabled", "true"),
                new XElement(Ns + "Hidden", "false"),
                new XElement(Ns + "RunOnlyIfIdle", "false"),
                new XElement(Ns + "WakeToRun", "false"),
                new XElement(Ns + "ExecutionTimeLimit", ExecutionTimeLimit),
                new XElement(Ns + "Priority", "7")),
            new XElement(Ns + "Actions",
                new XAttribute("Context", "Author"),
                new XElement(Ns + "Exec",
                    new XElement(Ns + "Command", "\"" + exePath + "\""),
                    new XElement(Ns + "Arguments", Arguments(schedule.Id)))));

        var settings = new XmlWriterSettings
        {
            Indent = true,
            IndentChars = "  ",
            NewLineChars = "\r\n",
            Encoding = Encoding.Unicode,
        };
        // StringWriter es UTF-16, así la declaración sale con encoding="utf-16".
        using var text = new StringWriter(CultureInfo.InvariantCulture);
        using (var writer = XmlWriter.Create(text, settings))
        {
            new XDocument(new XDeclaration("1.0", "utf-16", null), task).Save(writer);
        }
        return text.ToString();
    }

    private static IEnumerable<XElement> Triggers(ScheduledScanSettings schedule)
    {
        switch (schedule.Frequency)
        {
            case ScheduleFrequency.Daily:
                yield return Calendar(schedule.Time,
                    new XElement(Ns + "ScheduleByDay", new XElement(Ns + "DaysInterval", "1")));
                break;

            case ScheduleFrequency.Weekly:
                yield return Calendar(schedule.Time,
                    new XElement(Ns + "ScheduleByWeek",
                        new XElement(Ns + "DaysOfWeek", new XElement(Ns + schedule.DayOfWeek.ToString())),
                        new XElement(Ns + "WeeksInterval", "1")));
                break;

            case ScheduleFrequency.Monthly:
                var day = Math.Clamp(schedule.DayOfMonth, 1, 31);
                yield return Monthly(schedule.Time, day.ToString(CultureInfo.InvariantCulture), Enumerable.Range(1, 12));
                var shortMonths = ShortMonths(day);
                if (shortMonths.Count > 0)
                {
                    yield return Monthly(schedule.Time, "Last", shortMonths);
                }
                break;

            default:
                throw new ArgumentOutOfRangeException(nameof(schedule), schedule.Frequency, null);
        }
    }

    /// <summary>Meses (1-12) que en un año normal no tienen el día dado.</summary>
    internal static IReadOnlyList<int> ShortMonths(int day) =>
        [.. Enumerable.Range(1, 12).Where(m => DateTime.DaysInMonth(2026, m) < day)];

    private static XElement Monthly(TimeOnly time, string day, IEnumerable<int> months) =>
        Calendar(time,
            new XElement(Ns + "ScheduleByMonth",
                new XElement(Ns + "DaysOfMonth", new XElement(Ns + "Day", day)),
                new XElement(Ns + "Months", months.Select(m => new XElement(Ns + MonthNames[m - 1])))));

    private static XElement Calendar(TimeOnly time, XElement schedule) =>
        new(Ns + "CalendarTrigger",
            new XElement(Ns + "StartBoundary",
                BoundaryDate.ToDateTime(time).ToString("yyyy-MM-dd'T'HH:mm:ss", CultureInfo.InvariantCulture)),
            new XElement(Ns + "Enabled", "true"),
            schedule);

    /// <summary>Absoluta de Windows (<c>C:\…</c> o <c>\\servidor\…</c>), sin comillas; no depende del SO que ejecuta.</summary>
    internal static void ValidateExePath(string exePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(exePath);
        var absolute =
            (exePath.Length >= 3 && char.IsAsciiLetter(exePath[0]) && exePath[1] == ':' && exePath[2] is '\\' or '/')
            || exePath.StartsWith(@"\\", StringComparison.Ordinal);
        if (!absolute || exePath.Contains('"', StringComparison.Ordinal) || exePath.Any(char.IsControl))
        {
            throw new ArgumentException($"Ruta de ejecutable inválida para el Programador de tareas: '{exePath}'.", nameof(exePath));
        }
    }
}
