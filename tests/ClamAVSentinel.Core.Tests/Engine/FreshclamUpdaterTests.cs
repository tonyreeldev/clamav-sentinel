using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Signatures;

namespace ClamAVSentinel.Core.Tests.Engine;

public class FreshclamUpdaterTests
{
    private static FreshclamUpdater Create(TempDir tmp, FakeProcessRunner runner) =>
        new(runner, Path.Combine(tmp.Path, "freshclam.exe"), Path.Combine(tmp.Path, "db"), Path.Combine(tmp.Path, "freshclam.conf"));

    [Fact]
    public async Task DosLlamadasSimultaneas_EjecutanUnSoloFreshclam()
    {
        using var tmp = new TempDir();
        var release = new TaskCompletionSource();
        var runner = new FakeProcessRunner
        {
            OnRun = async (req, ct) =>
            {
                req.OnStdout?.Invoke("daily.cld updated (version: 27482, sigs: 2074596, f-level: 90, builder: raynman)");
                await release.Task.WaitAsync(ct);
                return new ProcessResult(0, false, false);
            },
        };
        var updater = Create(tmp, runner);
        var lines = new List<string>();
        updater.OutputLine += l => { lock (lines) { lines.Add(l); } };

        var first = updater.UpdateAsync();
        var second = updater.UpdateAsync();
        Assert.True(updater.IsRunning);
        release.SetResult();
        var results = await Task.WhenAll(first, second);

        Assert.Equal(1, runner.RunCount);
        Assert.All(results, r => Assert.IsType<UpdateResult.Updated>(r));
        Assert.Single(lines);
        Assert.False(updater.IsRunning);

        // Terminada la primera, una nueva llamada sí vuelve a ejecutar.
        await updater.UpdateAsync();
        Assert.Equal(2, runner.RunCount);
    }

    [Fact]
    public async Task UsaConfigPropiaYStdout()
    {
        using var tmp = new TempDir();
        var runner = new FakeProcessRunner();
        var updater = Create(tmp, runner);

        await updater.UpdateAsync();

        var args = runner.Requests.Single().Arguments;
        Assert.Equal(["--config-file=" + Path.Combine(tmp.Path, "freshclam.conf"), "--stdout"], args);
        var conf = File.ReadAllText(Path.Combine(tmp.Path, "freshclam.conf"));
        Assert.Contains("DatabaseDirectory " + Path.Combine(tmp.Path, "db"), conf);
        Assert.Contains("DatabaseMirror database.clamav.net", conf);
        Assert.True(Directory.Exists(Path.Combine(tmp.Path, "db")));
    }

    [Fact]
    public void ConfigExistente_NoSeSobrescribe()
    {
        using var tmp = new TempDir();
        var conf = Path.Combine(tmp.Path, "freshclam.conf");
        File.WriteAllText(conf, "DatabaseDirectory x\nHTTPProxyServer proxy.local\n");

        Create(tmp, new FakeProcessRunner()).EnsureConfig();

        Assert.Contains("HTTPProxyServer proxy.local", File.ReadAllText(conf));
    }

    [Fact]
    public void Interpretar_CodigosYSalida()
    {
        Assert.IsType<UpdateResult.UpToDate>(FreshclamUpdater.Interpret(new ProcessResult(1, false, false), []));
        Assert.IsType<UpdateResult.UpToDate>(FreshclamUpdater.Interpret(new ProcessResult(0, false, false),
            ["daily.cld database is up-to-date (version: 27482, sigs: 2074596, f-level: 90, builder: raynman)",
             "main.cvd database is up-to-date (version: 62, sigs: 6647427, f-level: 90, builder: sigmgr)"]));
        Assert.IsType<UpdateResult.Updated>(FreshclamUpdater.Interpret(new ProcessResult(0, false, false),
            ["daily.cld updated (version: 27483, sigs: 2074600, f-level: 90, builder: raynman)",
             "main.cvd database is up-to-date (version: 62, sigs: 6647427, f-level: 90, builder: sigmgr)"]));

        var failed = Assert.IsType<UpdateResult.Failed>(FreshclamUpdater.Interpret(new ProcessResult(57, false, false),
            ["ClamAV update process started", "ERROR: Can't connect to port 443 of host database.clamav.net", "WARNING: x"]));
        Assert.Equal(57, failed.ExitCode);
        Assert.Equal("ERROR: Can't connect to port 443 of host database.clamav.net", failed.Reason);

        Assert.Equal(FreshclamUpdater.TimeoutReason,
            Assert.IsType<UpdateResult.Failed>(FreshclamUpdater.Interpret(new ProcessResult(-1, true, false), [])).Reason);
        Assert.Equal(FreshclamUpdater.CancelledReason,
            Assert.IsType<UpdateResult.Failed>(FreshclamUpdater.Interpret(new ProcessResult(-1, false, true), [])).Reason);
    }
}
