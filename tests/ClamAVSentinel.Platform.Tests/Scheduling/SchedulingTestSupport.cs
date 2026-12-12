using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Platform.Tests.Scheduling;

/// <summary>Ejecutor falso: guarda cada pedido y responde con lo que diga el manejador.</summary>
internal sealed class FakeProcessRunner(Func<ProcessRequest, (int ExitCode, string[] Stdout, string[] Stderr)>? handler = null) : IProcessRunner
{
    public List<ProcessRequest> Requests { get; } = [];

    public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
    {
        Requests.Add(request);
        var (code, stdout, stderr) = handler?.Invoke(request) ?? (0, [], []);
        foreach (var line in stdout)
            request.OnStdout?.Invoke(line);
        foreach (var line in stderr)
            request.OnStderr?.Invoke(line);
        return Task.FromResult(new ProcessResult(code, TimedOut: false, Cancelled: false));
    }

    public IRunningProcess Start(ProcessRequest request) => throw new NotSupportedException();
}

internal static class Samples
{
    public static readonly Guid Id = Guid.Parse("3f2b8c1e-7a4d-4e9b-9c0a-5d6e7f809a1b");

    /// <summary>Ruta con espacios, tildes, eñe, &amp; y &lt; (el generador debe escaparlos).</summary>
    public const string WindowsExe = @"C:\Program Files\ClamAV Sentinel & Ñandú <beta>\ClamAVSentinel.exe";

    public const string MacExe = "/Applications/ClamAV Sentinel & Ñandú <beta>.app/Contents/MacOS/ClamAVSentinel";

    public static ScheduledScanSettings Daily => new() { Id = Id, Frequency = ScheduleFrequency.Daily, Time = new TimeOnly(12, 30) };

    public static ScheduledScanSettings Weekly(DayOfWeek day) =>
        new() { Id = Id, Frequency = ScheduleFrequency.Weekly, DayOfWeek = day, Time = new TimeOnly(8, 5) };

    public static ScheduledScanSettings Monthly(int day) =>
        new() { Id = Id, Frequency = ScheduleFrequency.Monthly, DayOfMonth = day, Time = new TimeOnly(23, 45) };

    /// <summary>Contenido de un archivo esperado (copiado al output), con saltos de línea normalizados.</summary>
    public static string Expected(string name) =>
        Normalize(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Scheduling", "Expected", name)));

    public static string Normalize(string text) => text.Replace("\r\n", "\n", StringComparison.Ordinal).TrimEnd('\n');
}
