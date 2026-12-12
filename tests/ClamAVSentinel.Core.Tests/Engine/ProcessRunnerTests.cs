using System.Diagnostics;
using ClamAVSentinel.Core.Engine;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ProcessRunnerTests
{
    [Fact]
    public async Task RunAsync_CapturaSalidaYCodigo()
    {
        var lines = new List<string>();
        var result = await new ProcessRunner().RunAsync(new ProcessRequest(Shell.Path, Shell.EchoArgs("hola"))
        {
            OnStdout = l => { lock (lines) { lines.Add(l); } },
        });

        Assert.True(result.Completed);
        Assert.Equal(0, result.ExitCode);
        Assert.Contains(lines, l => l.Trim() == "hola");
    }

    [Fact]
    public async Task RunAsync_CapturaStderrYCodigoDeError()
    {
        var errors = new List<string>();
        var result = await new ProcessRunner().RunAsync(new ProcessRequest(Shell.Path, Shell.FailArgs("fallo", 3))
        {
            OnStderr = l => { lock (errors) { errors.Add(l); } },
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Contains(errors, l => l.Trim() == "fallo");
    }

    [Fact]
    public async Task RunAsync_TiempoLimite_MataElArbol()
    {
        var pid = 0;
        var sw = Stopwatch.StartNew();
        var result = await new ProcessRunner().RunAsync(new ProcessRequest(Shell.Path, Shell.LongRunningArgs)
        {
            Timeout = TimeSpan.FromSeconds(1),
            OnStarted = p => pid = p,
        });
        sw.Stop();

        Assert.True(result.TimedOut);
        Assert.False(result.Cancelled);
        // Si el hijo (ping/sleep) siguiera vivo, la salida no se cerraría y tardaría ~10 s más.
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"Tardó {sw.Elapsed}");
        AssertProcessGone(pid);
    }

    [Fact]
    public async Task RunAsync_Cancelacion_MataElArbol()
    {
        var pid = 0;
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(1));
        var sw = Stopwatch.StartNew();
        var result = await new ProcessRunner().RunAsync(new ProcessRequest(Shell.Path, Shell.LongRunningArgs)
        {
            Timeout = TimeSpan.FromMinutes(5),
            OnStarted = p => pid = p,
        }, cts.Token);
        sw.Stop();

        Assert.True(result.Cancelled);
        Assert.False(result.TimedOut);
        Assert.True(sw.Elapsed < TimeSpan.FromSeconds(8), $"Tardó {sw.Elapsed}");
        AssertProcessGone(pid);
    }

    [Fact]
    public async Task RunAsync_RutaRelativa_SeRechaza()
    {
        await Assert.ThrowsAsync<ArgumentException>(() =>
            new ProcessRunner().RunAsync(new ProcessRequest("clamscan", [])));
    }

    [Fact]
    public async Task Start_DevuelveProcesoVivoQueSePuedeMatar()
    {
        using var process = new ProcessRunner().Start(new ProcessRequest(Shell.Path, Shell.LongRunningArgs));
        Assert.False(process.HasExited);
        Assert.Null(process.ExitCode);

        process.Kill();
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await process.WaitForExitAsync(cts.Token);
        Assert.True(process.HasExited);
    }

    private static void AssertProcessGone(int pid)
    {
        Assert.NotEqual(0, pid);
        try
        {
            using var p = Process.GetProcessById(pid);
            Assert.True(p.HasExited);
        }
        catch (ArgumentException)
        {
            // Ya no existe.
        }
    }
}
