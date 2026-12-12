using System.Globalization;
using System.Runtime.InteropServices;
using System.Text;
using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// Un LaunchAgent por análisis en <c>~/Library/LaunchAgents</c>, cargado con <c>launchctl bootstrap gui/&lt;uid&gt;</c>
/// y quitado con <c>launchctl bootout gui/&lt;uid&gt;/&lt;label&gt;</c>. Solo se listan los archivos con nuestro prefijo.
/// </summary>
public sealed partial class MacSchedulerBackend : ISchedulerBackend
{
    public const string LaunchctlPath = "/bin/launchctl";

    // bootout de algo que no está cargado: 3 (ESRCH, "No such process") o 113 ("Could not find specified service").
    private static readonly int[] NotLoadedExitCodes = [3, 113];

    private readonly IProcessRunner _runner;
    private readonly string _agentsDirectory;
    private readonly Func<uint> _getUid;

    /// <param name="runner">Ejecutor de procesos.</param>
    /// <param name="agentsDirectory">Carpeta de LaunchAgents; nula = <c>~/Library/LaunchAgents</c>.</param>
    /// <param name="getUid">uid del usuario; nulo = <c>getuid()</c>.</param>
    public MacSchedulerBackend(IProcessRunner runner, string? agentsDirectory = null, Func<uint>? getUid = null)
    {
        ArgumentNullException.ThrowIfNull(runner);
        _runner = runner;
        _agentsDirectory = agentsDirectory ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.UserProfile), "Library", "LaunchAgents");
        _getUid = getUid ?? getuid;
    }

    public Task<IReadOnlyList<Guid>> ListAsync()
    {
        var ids = new List<Guid>();
        if (Directory.Exists(_agentsDirectory))
        {
            foreach (var file in Directory.EnumerateFiles(_agentsDirectory, LaunchAgentPlist.LabelPrefix + "*.plist"))
            {
                var name = Path.GetFileNameWithoutExtension(file);
                if (Guid.TryParseExact(name[LaunchAgentPlist.LabelPrefix.Length..], "D", out var id))
                {
                    ids.Add(id);
                }
            }
        }
        return Task.FromResult<IReadOnlyList<Guid>>([.. ids.Order()]);
    }

    public async Task CreateOrUpdateAsync(ScheduledScanSettings schedule, string exePath)
    {
        ArgumentNullException.ThrowIfNull(schedule);
        var plist = LaunchAgentPlist.Generate(schedule, exePath);
        var path = PlistPath(schedule.Id);

        // Si ya estaba cargado se descarga antes (bootstrap de algo cargado falla); que no estuviera no es error.
        await SchedulerCommand.RunAsync(_runner, LaunchctlPath, ["bootout", ServiceTarget(schedule.Id)]).ConfigureAwait(false);

        Directory.CreateDirectory(_agentsDirectory);
        var temp = path + ".tmp";
        await File.WriteAllTextAsync(temp, plist, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false)).ConfigureAwait(false);
        File.Move(temp, path, overwrite: true);

        await SchedulerCommand.RunCheckedAsync(_runner, LaunchctlPath, ["bootstrap", Domain(), path]).ConfigureAwait(false);
    }

    public async Task DeleteAsync(Guid id)
    {
        var output = await SchedulerCommand.RunAsync(_runner, LaunchctlPath, ["bootout", ServiceTarget(id)]).ConfigureAwait(false);
        File.Delete(PlistPath(id));
        if (output.ExitCode != 0 && !NotLoadedExitCodes.Contains(output.ExitCode))
        {
            throw SchedulerCommand.Failure(LaunchctlPath, output);
        }
    }

    internal string PlistPath(Guid id) => Path.Combine(_agentsDirectory, LaunchAgentPlist.FileName(id));

    private string Domain() => "gui/" + _getUid().ToString(CultureInfo.InvariantCulture);

    private string ServiceTarget(Guid id) => Domain() + "/" + LaunchAgentPlist.Label(id);

    [LibraryImport("libc")]
    private static partial uint getuid();
}
