using System.Text;
using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Tareas de Task Scheduler en la carpeta <c>\ClamAV Sentinel\</c>, con <c>schtasks.exe</c> por ruta absoluta y
/// argumentos en lista (nada de PowerShell ni de cadenas de shell). Sin privilegios elevados: la tarea es del usuario.
/// </summary>
public sealed class WindowsSchedulerBackend : ISchedulerBackend
{
    private readonly IProcessRunner _runner;
    private readonly string _tempDirectory;

    /// <param name="runner">Ejecutor de procesos.</param>
    /// <param name="schtasksPath">Ruta absoluta de schtasks.exe; nula = <see cref="DefaultSchtasksPath"/>.</param>
    /// <param name="tempDirectory">Carpeta para el XML temporal; nula = la temporal del usuario.</param>
    public WindowsSchedulerBackend(IProcessRunner runner, string? schtasksPath = null, string? tempDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        SchtasksPath = schtasksPath ?? DefaultSchtasksPath();
        _tempDirectory = tempDirectory ?? Path.GetTempPath();
    }

    public string SchtasksPath { get; }

    /// <summary><c>%SystemRoot%\System32\schtasks.exe</c> (nunca se busca en el PATH).</summary>
    public static string DefaultSchtasksPath()
    {
        var root = Environment.GetEnvironmentVariable("SystemRoot");
        if (string.IsNullOrEmpty(root) || !Path.IsPathFullyQualified(root))
        {
            root = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        }
        return Path.Combine(root, "System32", "schtasks.exe");
    }

    public async Task<IReadOnlyList<Guid>> ListAsync()
    {
        var output = await SchedulerCommand.RunCheckedAsync(_runner, SchtasksPath, ["/query", "/fo", "csv", "/nh"]).ConfigureAwait(false);
        return ParseList(output.Stdout);
    }

    public async Task CreateOrUpdateAsync(ScheduledScanSettings schedule, string exePath)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var xml = WindowsTaskXml.Generate(schedule, exePath);

        Directory.CreateDirectory(_tempDirectory);
        var file = Path.Combine(_tempDirectory, $"clamav-sentinel-task-{Guid.NewGuid():N}.xml");
        try
        {
            // UTF-16 LE con BOM, como lo exporta y lo espera schtasks.
            await File.WriteAllTextAsync(file, xml, Encoding.Unicode).ConfigureAwait(false);
            await SchedulerCommand.RunCheckedAsync(_runner, SchtasksPath,
                ["/create", "/xml", file, "/tn", WindowsTaskXml.TaskName(schedule.Id), "/f"]).ConfigureAwait(false);
        }
        finally
        {
            TryDelete(file);
        }
    }

    public Task DeleteAsync(Guid id) =>
        SchedulerCommand.RunCheckedAsync(_runner, SchtasksPath, ["/delete", "/tn", WindowsTaskXml.TaskName(id), "/f"]);

    /// <summary>
    /// Lee la salida de <c>schtasks /query /fo csv /nh</c> (primera columna = nombre completo entre comillas) y se
    /// queda con las tareas directas de nuestra carpeta cuyo nombre es un Guid. Lo demás (ajeno) se ignora.
    /// </summary>
    internal static IReadOnlyList<Guid> ParseList(IEnumerable<string> lines)
    {
        var ids = new List<Guid>();
        foreach (var raw in lines)
        {
            var line = raw.Trim();
            if (line.Length < 2 || line[0] != '"')
            {
                continue;
            }
            var end = line.IndexOf('"', 1);
            if (end < 0)
            {
                continue;
            }
            var name = line[1..end];
            if (!name.StartsWith(WindowsTaskXml.TaskFolder, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            var leaf = name[WindowsTaskXml.TaskFolder.Length..];
            if (Guid.TryParseExact(leaf, "D", out var id) && !ids.Contains(id))
            {
                ids.Add(id);
            }
        }
        return ids;
    }

    private static void TryDelete(string file)
    {
        try
        {
            File.Delete(file);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
