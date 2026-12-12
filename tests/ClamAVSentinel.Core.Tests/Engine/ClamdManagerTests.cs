using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ClamdManagerTests
{
    private sealed class FakeVerifier(bool trusted) : IClamdOwnershipVerifier
    {
        public List<ClamdInstanceRecord> Checked { get; } = [];

        public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory)
        {
            Checked.Add(instance);
            return trusted;
        }
    }

    private static ClamdManagerOptions Options(TempDir tmp, string clamdPath) =>
        new(clamdPath, tmp.Sub("clamav"), tmp.Sub("db"), 400L * 1024 * 1024, 1024L * 1024 * 1024)
        {
            UseUnixSocket = false,
            StartupTimeout = TimeSpan.FromSeconds(10),
            PollInterval = TimeSpan.FromMilliseconds(100),
            ShutdownTimeout = TimeSpan.FromSeconds(1),
        };

    [Fact]
    public async Task InstanciaRegistradaNoConfiable_NoSeReutilizaNiSeLeHabla()
    {
        using var tmp = new TempDir();
        var fakeClamd = TempDir.Touch(tmp.Path, "clamd.exe");
        using var foreign = new FakeClamdServer();   // cualquiera que responde PONG
        using var ours = new FakeClamdServer();
        var options = Options(tmp, fakeClamd);
        ClamdInstanceFile.Write(options.InstanceFilePath,
            new ClamdInstanceRecord(Environment.ProcessId, ClamdEndpoint.Tcp(foreign.Port), fakeClamd, DateTimeOffset.Now));

        var runner = new FakeProcessRunner();
        var verifier = new FakeVerifier(trusted: false);
        await using var manager = new ClamdManager(options, runner, verifier, () => ours.Port);

        var endpoint = await manager.EnsureRunningAsync();

        Assert.Equal(ClamdEndpoint.Tcp(ours.Port), endpoint);
        Assert.Single(verifier.Checked);
        Assert.Equal(0, foreign.Connections);
        Assert.Equal(1, runner.StartCount);
        Assert.Equal(["--config-file=" + options.ConfigPath], runner.Requests[0].Arguments);
        Assert.Contains($"TCPSocket {ours.Port}", File.ReadAllText(options.ConfigPath));

        var recorded = ClamdInstanceFile.TryRead(options.InstanceFilePath);
        Assert.NotNull(recorded);
        Assert.Equal(424242, recorded.Pid);
        Assert.Equal(ClamdEndpoint.Tcp(ours.Port), recorded.Endpoint);
    }

    [Fact]
    public async Task InstanciaConfiable_SeReutilizaSinArrancarOtra()
    {
        using var tmp = new TempDir();
        var fakeClamd = TempDir.Touch(tmp.Path, "clamd.exe");
        using var existing = new FakeClamdServer();
        var options = Options(tmp, fakeClamd);
        ClamdInstanceFile.Write(options.InstanceFilePath,
            new ClamdInstanceRecord(Environment.ProcessId, ClamdEndpoint.Tcp(existing.Port), fakeClamd, DateTimeOffset.Now));

        var runner = new FakeProcessRunner();
        var manager = new ClamdManager(options, runner, new FakeVerifier(trusted: true), () => throw new InvalidOperationException());

        var endpoint = await manager.EnsureRunningAsync();

        Assert.Equal(ClamdEndpoint.Tcp(existing.Port), endpoint);
        Assert.Equal(0, runner.StartCount);
        Assert.Contains("zPING", existing.Commands);
    }

    [Fact]
    public async Task RegistroConOtraRutaDeClamd_NoSeReutiliza()
    {
        using var tmp = new TempDir();
        var fakeClamd = TempDir.Touch(tmp.Path, "clamd.exe");
        using var foreign = new FakeClamdServer();
        using var ours = new FakeClamdServer();
        var options = Options(tmp, fakeClamd);
        ClamdInstanceFile.Write(options.InstanceFilePath,
            new ClamdInstanceRecord(1234, ClamdEndpoint.Tcp(foreign.Port), Path.Combine(tmp.Path, "otro", "clamd.exe"), DateTimeOffset.Now));

        var runner = new FakeProcessRunner();
        var manager = new ClamdManager(options, runner, new FakeVerifier(trusted: true), () => ours.Port);

        Assert.Equal(ClamdEndpoint.Tcp(ours.Port), await manager.EnsureRunningAsync());
        Assert.Equal(0, foreign.Connections);
    }

    [Fact]
    public async Task ClamdQueSaleAlArrancar_ErrorClaroConStderr()
    {
        using var tmp = new TempDir();
        var options = Options(tmp, Shell.Path) with
        {
            BuildArguments = _ => Shell.FailArgs("firmas-no-encontradas", 3),
        };
        var manager = new ClamdManager(options, new ProcessRunner(), new FakeVerifier(false));

        var ex = await Assert.ThrowsAsync<ClamdStartException>(() => manager.EnsureRunningAsync());

        Assert.Equal(3, ex.ExitCode);
        Assert.Contains(ex.LastOutput, l => l.Contains("firmas-no-encontradas", StringComparison.Ordinal));
        Assert.Contains("firmas-no-encontradas", ex.Message, StringComparison.Ordinal);
        Assert.Null(ClamdInstanceFile.TryRead(options.InstanceFilePath));
    }

    [Fact]
    public async Task ClamdQueNoResponde_SeMataYDaError()
    {
        using var tmp = new TempDir();
        var fakeClamd = TempDir.Touch(tmp.Path, "clamd.exe");
        var options = Options(tmp, fakeClamd) with { StartupTimeout = TimeSpan.FromSeconds(1) };
        var runner = new FakeProcessRunner();
        var silentPort = ClamdManager.GetFreeLoopbackPort();
        var manager = new ClamdManager(options, runner, new FakeVerifier(false), () => silentPort);

        await Assert.ThrowsAsync<ClamdStartException>(() => manager.EnsureRunningAsync());

        Assert.True(runner.LastProcess!.Killed);
    }

    [Fact]
    public async Task Shutdown_EnviaShutdownYBorraElRegistro()
    {
        using var tmp = new TempDir();
        var fakeClamd = TempDir.Touch(tmp.Path, "clamd.exe");
        FakeProcessRunner? runnerRef = null;
        using var ours = new FakeClamdServer(cmd =>
        {
            if (cmd == "zSHUTDOWN")
            {
                runnerRef!.LastProcess!.Exit(0);
                return null;
            }
            return cmd == "zPING" ? "PONG" : null;
        });
        var options = Options(tmp, fakeClamd);
        var runner = runnerRef = new FakeProcessRunner();
        var manager = new ClamdManager(options, runner, new FakeVerifier(false), () => ours.Port);

        await manager.EnsureRunningAsync();
        Assert.True(File.Exists(options.InstanceFilePath));

        await manager.ShutdownAsync();

        Assert.Contains("zSHUTDOWN", ours.Commands);
        Assert.False(runner.LastProcess!.Killed);
        Assert.False(File.Exists(options.InstanceFilePath));
        Assert.Null(manager.CurrentEndpoint);
    }

    [Fact]
    public void PuertoLibre_EsValido()
    {
        var port = ClamdManager.GetFreeLoopbackPort();
        Assert.InRange(port, 1, 65535);
    }
}
