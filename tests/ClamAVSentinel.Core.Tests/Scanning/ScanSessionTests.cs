using System.Net.Sockets;
using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using FakeProcessRunner = ClamAVSentinel.Core.Tests.Engine.FakeProcessRunner;

namespace ClamAVSentinel.Core.Tests.Scanning;

public class ScanSessionTests : IDisposable
{
    private readonly ScanFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task TodoLimpio_CompletaConExitoEnHistorialYLog()
    {
        _fx.CreateMany(10);
        _fx.Create(Path.Combine("sub", "x.bin"));
        var scanner = new FakeScanner();
        var session = _fx.Custom(_fx.Env(scanner: scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(ScanState.Completed, result.State);
        Assert.Equal(ScanEngineKind.Clamd, result.Engine);
        Assert.Equal(11, result.FilesScanned);
        Assert.True(result.IsClean);
        Assert.Equal(HistoryStatus.Success, result.Status);
        Assert.Equal(11, scanner.Calls);
        var entries = _fx.History.Recent(10);
        Assert.Contains(entries, e => e.Kind == HistoryKind.ScanStarted && e.LogId == result.LogId);
        var finished = Assert.Single(entries, e => e.Kind == HistoryKind.ScanFinished);
        Assert.Equal(HistoryStatus.Success, finished.Status);
        Assert.Equal(11, finished.FilesScanned);
        Assert.Equal(HistoryScanType.Custom, finished.ScanType);
        var log = Logging.OperationLog.Read(_fx.LogsDir, ScanSession.LogCategory, result.LogId!.Value.ToString("D"));
        Assert.Contains("Resumen", log);
        // El total contado en segundo plano coincide.
        Assert.Equal(11, session.GetProgress().EstimatedTotal);
    }

    [Fact]
    public async Task Pausa_DetieneElReparto_YReanudarContinua()
    {
        _fx.CreateMany(60);
        var scanner = new FakeScanner(delay: TimeSpan.FromMilliseconds(15));
        var session = _fx.Custom(_fx.Env(AppSettings.Default with { ScanConnections = 2 }, scanner));
        _ = session.StartAsync();

        await Wait.UntilAsync(() => scanner.Calls >= 5);
        Assert.True(session.Pause());
        Assert.Equal(ScanState.Paused, session.State);
        // Los que estaban en curso terminan; después no se envía nada más.
        await Wait.UntilAsync(() => scanner.InFlight == 0);
        await Task.Delay(50);
        var callsWhilePaused = scanner.Calls;
        await Task.Delay(300);
        Assert.Equal(callsWhilePaused, scanner.Calls);
        Assert.True(callsWhilePaused < 60);

        Assert.True(session.Resume());
        var result = await session.Completion.WithTimeout();

        Assert.Equal(ScanState.Completed, result.State);
        Assert.Equal(60, result.FilesScanned);
        Assert.Equal(60, scanner.Calls);
    }

    [Fact]
    public async Task Cancelar_TerminaComoCancelado_SinExitoEnHistorialNiEventosTardios()
    {
        _fx.CreateMany(300);
        // Todo "infectado" para que haya eventos de detección continuamente.
        var scanner = new FakeScanner(_ => new ScanReply.Infected("Test.Sig"), TimeSpan.FromMilliseconds(5));
        var session = _fx.Custom(_fx.Env(scanner: scanner));
        var afterCancel = 0;
        var cancelled = false;
        var finishedStates = new List<ScanState>();
        session.ProgressChanged += (_, _) => { if (Volatile.Read(ref cancelled)) Interlocked.Increment(ref afterCancel); };
        session.ThreatDetected += (_, _) => { if (Volatile.Read(ref cancelled)) Interlocked.Increment(ref afterCancel); };
        session.Finished += (_, r) => finishedStates.Add(r.State);
        _ = session.StartAsync();

        await Wait.UntilAsync(() => scanner.Calls >= 20);
        session.Cancel();
        // Un evento que ya estaba saliendo justo al cancelar puede llegar; se cuenta desde aquí.
        await Task.Delay(20);
        Volatile.Write(ref cancelled, true);
        var result = await session.Completion.WithTimeout();
        await Task.Delay(100);

        Assert.Equal(ScanState.Cancelled, result.State);
        Assert.Equal(ScanState.Cancelled, session.State);
        Assert.Equal(HistoryStatus.Cancelled, result.Status);
        Assert.Equal(0, afterCancel);
        Assert.Equal([ScanState.Cancelled], finishedStates);
        Assert.True(scanner.Calls < 300);
        var finished = Assert.Single(_fx.History.Recent(10), e => e.Kind == HistoryKind.ScanFinished);
        Assert.Equal(HistoryStatus.Cancelled, finished.Status);
        // Cancelar otra vez o pausar ya no hace nada.
        session.Cancel();
        Assert.False(session.Pause());
        Assert.Equal(ScanState.Cancelled, session.State);
    }

    [Fact]
    public async Task CancelarEnPausa_TerminaCancelado()
    {
        // Trabajo de sobra (~2 s) para que siga en curso al pausar aunque la máquina vaya cargada.
        _fx.CreateMany(200);
        var scanner = new FakeScanner(delay: TimeSpan.FromMilliseconds(40));
        var session = _fx.Custom(_fx.Env(scanner: scanner));
        _ = session.StartAsync();
        await Wait.UntilAsync(() => scanner.Calls >= 3);
        session.Pause();

        session.Cancel();
        var result = await session.Completion.WithTimeout();

        Assert.Equal(ScanState.Cancelled, result.State);
    }

    [Fact]
    public async Task ArchivoSobreElLimite_SeOmite_NuncaLimpio()
    {
        var big = _fx.Create("grande.iso", 2 * 1024 * 1024 + 1);
        _fx.Create("chico.txt");
        var scanner = new FakeScanner();
        var session = _fx.Custom(_fx.Env(AppSettings.Default with { MaxFileSizeMb = 2 }, scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.FilesScanned);
        Assert.Equal(1, result.Skipped);
        Assert.DoesNotContain(big, scanner.Paths);
        Assert.Equal(big, Assert.Single(result.SkippedFiles).Path);
        Assert.False(result.IsClean);
        Assert.Equal(HistoryStatus.Warning, result.Status);
        Assert.Equal(1, _fx.History.Recent(5).Single(e => e.Kind == HistoryKind.ScanFinished).Skipped);
    }

    [Fact]
    public async Task LimitsExceeded_CuentaComoOmitidoConLaFirma()
    {
        var a = _fx.Create("comprimido.zip");
        _fx.Create("otro.txt");
        var scanner = new FakeScanner(p => p == a
            ? new ScanReply.LimitsExceeded("Heuristics.Limits.Exceeded.MaxScanSize")
            : new ScanReply.Clean());
        var session = _fx.Custom(_fx.Env(scanner: scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.Skipped);
        Assert.Equal(1, result.FilesScanned);
        Assert.Equal(0, result.ThreatsFound);
        var skip = Assert.Single(result.SkippedFiles);
        Assert.Equal("Heuristics.Limits.Exceeded.MaxScanSize", skip.Reason);
        Assert.Equal(HistoryStatus.Warning, result.Status);
    }

    [Fact]
    public async Task ErroresDelMotor_SeCuentan()
    {
        var a = _fx.Create("a.bin");
        var b = _fx.Create("b.bin");
        _fx.Create("c.bin");
        var scanner = new FakeScanner(p =>
            p == a ? new ScanReply.Error("Access denied")
            : p == b ? throw new SocketException((int)SocketError.ConnectionRefused)
            : new ScanReply.Clean());
        var session = _fx.Custom(_fx.Env(scanner: scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(ScanState.Completed, result.State);
        Assert.Equal(2, result.Errors);
        Assert.Equal(1, result.FilesScanned);
        Assert.Contains(result.ErrorList, e => e.Path == a && e.Message == "Access denied");
        Assert.Contains(result.ErrorList, e => e.Path == b);
        Assert.Equal(HistoryStatus.Warning, result.Status);
    }

    [Fact]
    public async Task Deteccion_ConSeveridad_YQuedaParaLaUISinCuarentenaAutomatica()
    {
        var bad = _fx.Create("malo.exe");
        _fx.Create("bueno.txt");
        var scanner = new FakeScanner(p => p == bad ? new ScanReply.Infected("PUA.Win.Tool") : new ScanReply.Clean());
        var session = _fx.Custom(_fx.Env(AppSettings.Default with { AutoQuarantine = false }, scanner) with { Quarantine = _fx.Quarantine() });
        var events = new List<ScanDetectionEventArgs>();
        session.ThreatDetected += (_, e) => { lock (events) events.Add(e); };

        var result = await session.StartAsync().WithTimeout();

        var d = Assert.Single(result.Detections);
        Assert.Equal(bad, d.Path);
        Assert.Equal(Quarantine.Severity.Pua, d.Severity);
        Assert.Null(result.Quarantine);
        Assert.True(File.Exists(bad));
        Assert.Equal(session.Id, Assert.Single(events).SessionId);
        Assert.Equal(HistoryStatus.Warning, result.Status);
    }

    [Fact]
    public async Task CuarentenaAutomatica_MueveYAnotaCadaElemento()
    {
        var bad1 = _fx.Create("malo1.exe");
        var bad2 = _fx.Create(Path.Combine("sub", "malo2.exe"));
        _fx.Create("bueno.txt");
        var scanner = new FakeScanner(p => p == bad1 || p == bad2 ? new ScanReply.Infected("Win.Test.EICAR_HDB-1") : new ScanReply.Clean());
        var env = _fx.Env(AppSettings.Default with { AutoQuarantine = true }, scanner) with { Quarantine = _fx.Quarantine() };
        var session = _fx.Custom(env);

        var result = await session.StartAsync().WithTimeout();

        Assert.NotNull(result.Quarantine);
        Assert.Equal(2, result.Quarantine!.Succeeded.Count);
        Assert.False(File.Exists(bad1));
        Assert.False(File.Exists(bad2));
        var entries = _fx.History.Recent(20);
        Assert.Contains(entries, e => e.Kind == HistoryKind.Quarantined && e.Details[HistoryDetailKeys.Path] == bad1 && e.LogId == result.LogId);
        Assert.Contains(entries, e => e.Kind == HistoryKind.Quarantined && e.Details[HistoryDetailKeys.Path] == bad2);
        Assert.Equal(HistoryStatus.Warning, entries.Single(e => e.Kind == HistoryKind.ScanFinished).Status);
    }

    [Theory]
    [InlineData(false, true, true)]   // Programado con "cuarentena" aunque el ajuste general esté apagado.
    [InlineData(true, false, false)]  // Programado con "solo informar" aunque el ajuste general esté encendido.
    [InlineData(true, null, true)]    // Sin acción propia: manda el ajuste general.
    public async Task CuarentenaDelAnalisis_PrevaleceSobreElAjusteGeneral(bool general, bool? request, bool expectMoved)
    {
        var bad = _fx.Create("malo.exe");
        var scanner = new FakeScanner(p => p == bad ? new ScanReply.Infected("Win.Test.EICAR_HDB-1") : new ScanReply.Clean());
        var env = _fx.Env(AppSettings.Default with { AutoQuarantine = general }, scanner) with { Quarantine = _fx.Quarantine() };
        var session = new ScanSession(ScanRequest.Custom([_fx.Files], scheduled: true) with { AutoQuarantine = request }, env);

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.ThreatsFound);
        Assert.Equal(expectMoved, !File.Exists(bad));
        Assert.Equal(expectMoved, result.Quarantine is not null);
    }

    [Fact]
    public async Task ExclusionesDeAjustes_SeRespetan()
    {
        _fx.Create("a.txt");
        _fx.Create("disco.vhdx");
        _fx.Create(Path.Combine("node_modules", "x.js"));
        var scanner = new FakeScanner();
        var settings = AppSettings.Default with { Exclusions = ["*.vhdx", Path.Combine(_fx.Files, "node_modules")] };
        var session = _fx.Custom(_fx.Env(settings, scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.FilesScanned);
        Assert.Equal(Path.Combine(_fx.Files, "a.txt"), Assert.Single(scanner.Paths));
    }

    [Fact]
    public async Task SinSubcarpetas_SoloPrimerNivel()
    {
        _fx.Create("a.txt");
        _fx.Create(Path.Combine("sub", "b.txt"));
        var scanner = new FakeScanner();
        var session = _fx.Custom(_fx.Env(scanner: scanner), recursive: false);

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.FilesScanned);
    }

    [Fact]
    public async Task RutaInexistente_CuentaComoError()
    {
        var scanner = new FakeScanner();
        var missing = Path.Combine(_fx.Files, "no-existe");
        var session = new ScanSession(ScanRequest.Custom([missing]), _fx.Env(scanner: scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(1, result.Errors);
        Assert.Equal(missing, Assert.Single(result.ErrorList).Path);
        Assert.False(result.IsClean);
    }

    [Fact]
    public async Task PlanB_Codigo2_NuncaLimpio()
    {
        var a = _fx.Create("a: con dos puntos.txt".Replace(":", OperatingSystem.IsWindows() ? "_" : ":", StringComparison.Ordinal));
        var b = _fx.Create("b.txt");
        var runner = new FakeProcessRunner();
        string? listContent = null;
        runner.OnRun = (req, _) =>
        {
            listContent = File.ReadAllText(req.Arguments[0]["--file-list=".Length..]);
            req.OnStdout!(a + ": Win.Test.EICAR_HDB-1 FOUND");
            req.OnStderr!(b + ": Can't open file: Permission denied ERROR");
            return Task.FromResult(new ProcessResult(2, false, false));
        };
        var env = _fx.Env() with
        {
            Scanners = new FakeScannerProvider(new FakeScanner(), new ClamdStartException("clamd terminó al arrancar (código 1).", 1, [])),
            ProcessRunner = runner,
            DatabaseDirectory = Path.Combine(_fx.Data, "db"),
        };
        var session = _fx.Custom(env);

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(ScanEngineKind.Clamscan, result.Engine);
        Assert.NotNull(result.FallbackReason);
        Assert.Contains("clamd", result.FallbackReason);
        Assert.Equal(ScanState.Failed, result.State);
        Assert.Equal(HistoryStatus.Error, result.Status);
        Assert.False(result.IsClean);
        Assert.Equal(a, Assert.Single(result.Detections).Path);
        Assert.Contains(result.ErrorList, e => e.Path == b && e.Message == "Can't open file: Permission denied");
        Assert.True(result.Errors >= 2);
        Assert.NotNull(listContent);
        Assert.Contains(a + "\n", listContent);
        Assert.Contains(b + "\n", listContent);
        // La lista temporal se borra.
        Assert.Empty(Directory.GetFiles(_fx.WorkDir));
        var args = runner.Requests.Single().Arguments;
        Assert.Contains("--no-summary", args);
        Assert.Contains("--database=" + Path.Combine(_fx.Data, "db"), args);
        Assert.Equal(HistoryStatus.Error, _fx.History.Recent(5).Single(e => e.Kind == HistoryKind.ScanFinished).Status);
    }

    [Fact]
    public async Task PlanB_SinClamd_Codigo1_CompletaConDeteccion()
    {
        var a = _fx.Create("a.txt");
        _fx.Create("b.txt");
        _fx.Create("grande.bin", 2 * 1024 * 1024 + 5);
        var runner = new FakeProcessRunner
        {
            OnRun = (req, _) =>
            {
                req.OnStdout!(a + ": Eicar-Signature FOUND");
                return Task.FromResult(new ProcessResult(1, false, false));
            },
        };
        var env = _fx.Env(AppSettings.Default with { MaxFileSizeMb = 2 }) with
        {
            Installation = new ClamAvInstallation(_fx.Fake("clamscan"), null, null, ClamAvSource.KnownLocation),
            ProcessRunner = runner,
        };

        var result = await _fx.Custom(env).StartAsync().WithTimeout();

        Assert.Equal(ScanEngineKind.Clamscan, result.Engine);
        Assert.Equal(ScanState.Completed, result.State);
        Assert.Equal(2, result.FilesScanned);
        Assert.Equal(1, result.Skipped);
        Assert.Single(result.Detections);
        Assert.Equal(HistoryStatus.Warning, result.Status);
    }

    [Fact]
    public async Task SinMotor_Falla()
    {
        _fx.Create("a.txt");
        var env = _fx.Env() with { Installation = null, Scanners = null };

        var result = await _fx.Custom(env).StartAsync().WithTimeout();

        Assert.Equal(ScanState.Failed, result.State);
        Assert.Equal(HistoryStatus.Error, result.Status);
        Assert.NotNull(result.FailureMessage);
    }

    [Fact]
    public async Task EventosLlevanElIdDeLaSesion()
    {
        _fx.CreateMany(5);
        var session = _fx.Custom(_fx.Env(scanner: new FakeScanner()));
        var ids = new List<Guid>();
        session.ProgressChanged += (_, p) => { lock (ids) ids.Add(p.SessionId); };
        session.StateChanged += (_, s) => { lock (ids) ids.Add(s.SessionId); };

        var result = await session.StartAsync().WithTimeout();

        Assert.NotEmpty(ids);
        lock (ids)
        {
            Assert.All(ids, id => Assert.Equal(session.Id, id));
        }
        Assert.Equal(session.Id, result.Id);
    }

    [Fact]
    public async Task ArchivoQueDesaparece_NoEsError()
    {
        var a = _fx.Create("a.tmp");
        _fx.Create("b.bin");
        var scanner = new FakeScanner(p =>
        {
            if (p != a)
                return new ScanReply.Clean();
            File.Delete(a); // otro programa lo borró mientras se analizaba
            return new ScanReply.Error("File path check failure: No such file or directory.");
        });
        var session = _fx.Custom(_fx.Env(scanner: scanner));

        var result = await session.StartAsync().WithTimeout();

        Assert.Equal(0, result.Errors);
        Assert.Equal(1, session.Gone);
        Assert.Equal(HistoryStatus.Success, result.Status);
    }
}
