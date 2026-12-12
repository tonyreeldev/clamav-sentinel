using System.Diagnostics;
using System.Text;

namespace ClamAVSentinel.Core.Engine;

/// <summary>Implementación multiplataforma de <see cref="IProcessRunner"/> sobre <see cref="Process"/>.</summary>
public sealed class ProcessRunner : IProcessRunner
{
    // Decodificación tolerante: un byte inválido se reemplaza en vez de lanzar (freshclam/clamd pueden mezclar codificaciones).
    private static readonly Encoding LossyUtf8 = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false, throwOnInvalidBytes: false);

    private static readonly TimeSpan KillGrace = TimeSpan.FromSeconds(10);

    public async Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
    {
        using var process = StartProcess(request);
        using var timeoutCts = new CancellationTokenSource();
        if (request.Timeout is { } timeout)
        {
            timeoutCts.CancelAfter(timeout);
        }
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);

        try
        {
            // WaitForExitAsync también espera el fin de stdout/stderr, así no se pierden las últimas líneas.
            await process.WaitForExitAsync(linked.Token).ConfigureAwait(false);
            return new ProcessResult(process.ExitCode, TimedOut: false, Cancelled: false);
        }
        catch (OperationCanceledException)
        {
            await KillTreeAndWaitAsync(process).ConfigureAwait(false);
            var cancelled = cancellationToken.IsCancellationRequested;
            var exitCode = process.HasExited ? process.ExitCode : -1;
            return new ProcessResult(exitCode, TimedOut: !cancelled, Cancelled: cancelled);
        }
    }

    public IRunningProcess Start(ProcessRequest request) => new RunningProcess(StartProcess(request));

    private static Process StartProcess(ProcessRequest request)
    {
        // Ruta absoluta obligatoria: nunca se busca en la carpeta actual ni en el PATH.
        if (!Path.IsPathFullyQualified(request.FileName))
        {
            throw new ArgumentException($"Se requiere una ruta absoluta: '{request.FileName}'.", nameof(request));
        }

        var psi = new ProcessStartInfo(request.FileName)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            StandardOutputEncoding = LossyUtf8,
            StandardErrorEncoding = LossyUtf8,
        };
        foreach (var arg in request.Arguments)
        {
            psi.ArgumentList.Add(arg);
        }
        if (request.WorkingDirectory is not null)
        {
            psi.WorkingDirectory = request.WorkingDirectory;
        }

        var process = new Process { StartInfo = psi, EnableRaisingEvents = true };
        process.OutputDataReceived += (_, e) => Deliver(request.OnStdout, e.Data);
        process.ErrorDataReceived += (_, e) => Deliver(request.OnStderr, e.Data);
        try
        {
            process.Start();
        }
        catch
        {
            process.Dispose();
            throw;
        }
        process.BeginOutputReadLine();
        process.BeginErrorReadLine();
        request.OnStarted?.Invoke(process.Id);
        return process;
    }

    private static void Deliver(Action<string>? callback, string? line)
    {
        if (callback is null || line is null)
        {
            return;
        }
        try
        {
            callback(line);
        }
        catch
        {
            // Un fallo del consumidor no debe tumbar la app desde un hilo del pool.
        }
    }

    internal static async Task KillTreeAndWaitAsync(Process process)
    {
        try
        {
            process.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException)
        {
            // Ya había terminado.
        }
        catch (System.ComponentModel.Win32Exception)
        {
            // Sin permiso o terminando; se espera igual.
        }

        using var grace = new CancellationTokenSource(KillGrace);
        try
        {
            await process.WaitForExitAsync(grace.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
        }
    }

    private sealed class RunningProcess(Process process) : IRunningProcess
    {
        public int Id { get; } = process.Id;

        public bool HasExited => SafeHasExited();

        public int? ExitCode => SafeHasExited() ? process.ExitCode : null;

        public async Task<int> WaitForExitAsync(CancellationToken cancellationToken = default)
        {
            await process.WaitForExitAsync(cancellationToken).ConfigureAwait(false);
            return process.ExitCode;
        }

        public void Kill()
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch (InvalidOperationException)
            {
            }
            catch (System.ComponentModel.Win32Exception)
            {
            }
        }

        public void Dispose() => process.Dispose();

        private bool SafeHasExited()
        {
            try
            {
                return process.HasExited;
            }
            catch (InvalidOperationException)
            {
                return true;
            }
        }
    }
}
