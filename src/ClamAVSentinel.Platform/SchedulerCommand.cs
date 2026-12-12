using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Scheduling;

namespace ClamAVSentinel.Platform;

/// <summary>Salida de un comando del programador (schtasks, launchctl).</summary>
internal sealed record SchedulerCommandOutput(int ExitCode, IReadOnlyList<string> Stdout, IReadOnlyList<string> Stderr)
{
    /// <summary>Texto para el mensaje de error: stderr si hay, si no stdout.</summary>
    public string Detail => string.Join(" ", (Stderr.Count > 0 ? Stderr : Stdout).Select(l => l.Trim()).Where(l => l.Length > 0));
}

/// <summary>Ejecuta comandos del programador con argumentos en lista y tiempo límite.</summary>
internal static class SchedulerCommand
{
    public static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Ejecuta y devuelve la salida sin mirar el código (lo decide quien llama).</summary>
    public static async Task<SchedulerCommandOutput> RunAsync(IProcessRunner runner, string fileName, IReadOnlyList<string> arguments)
    {
        var stdout = new List<string>();
        var stderr = new List<string>();
        var request = new ProcessRequest(fileName, arguments)
        {
            Timeout = DefaultTimeout,
            OnStdout = line => { lock (stdout) stdout.Add(line); },
            OnStderr = line => { lock (stderr) stderr.Add(line); },
        };

        ProcessResult result;
        try
        {
            result = await runner.RunAsync(request).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            throw new SchedulerException(Strings.Format("SchedulerCommandFailed", Path.GetFileName(fileName), -1, ex.Message), ex);
        }
        if (!result.Completed)
        {
            throw new SchedulerException(Strings.Format("SchedulerCommandTimedOut", Path.GetFileName(fileName)));
        }
        lock (stdout)
        lock (stderr)
        {
            return new SchedulerCommandOutput(result.ExitCode, [.. stdout], [.. stderr]);
        }
    }

    /// <summary>Ejecuta y lanza <see cref="SchedulerException"/> si el código no es 0.</summary>
    public static async Task<SchedulerCommandOutput> RunCheckedAsync(IProcessRunner runner, string fileName, IReadOnlyList<string> arguments)
    {
        var output = await RunAsync(runner, fileName, arguments).ConfigureAwait(false);
        if (output.ExitCode != 0)
        {
            throw Failure(fileName, output);
        }
        return output;
    }

    public static SchedulerException Failure(string fileName, SchedulerCommandOutput output) =>
        new(Strings.Format("SchedulerCommandFailed", Path.GetFileName(fileName), output.ExitCode, output.Detail));
}

/// <summary>SO sin programador implementado (Linux por ahora, etapa 4): no lista nada y no registra nada.</summary>
public sealed class UnsupportedSchedulerBackend : ISchedulerBackend
{
    public Task<IReadOnlyList<Guid>> ListAsync() => Task.FromResult<IReadOnlyList<Guid>>([]);

    public Task CreateOrUpdateAsync(Core.Settings.ScheduledScanSettings schedule, string exePath) =>
        Task.FromException(new PlatformNotSupportedException(Strings.Get("SchedulerNotSupported")));

    public Task DeleteAsync(Guid id) =>
        Task.FromException(new PlatformNotSupportedException(Strings.Get("SchedulerNotSupported")));
}
