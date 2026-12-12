using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Scanning;

namespace ClamAVSentinel.Core.Tests.Scanning;

public class ScanCoordinatorTests : IDisposable
{
    private readonly ScanFixture _fx = new();

    public void Dispose() => _fx.Dispose();

    [Fact]
    public async Task SegundoInicio_SeRechazaAlInstante()
    {
        _fx.CreateMany(5);
        var scanner = new FakeScanner { Hold = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously) };
        var coordinator = new ScanCoordinator(() => _fx.Env(scanner: scanner));
        ScanSession? started = null;
        coordinator.SessionStarted += (_, s) => started = s;

        var first = coordinator.TryStart(ScanRequest.Custom([_fx.Files]));
        var second = coordinator.TryStart(ScanRequest.Quick());

        Assert.True(first.Started);
        Assert.Same(first.Session, started);
        Assert.False(second.Started);
        Assert.False(string.IsNullOrWhiteSpace(second.Error));
        Assert.Same(first.Session, coordinator.Current);
        Assert.True(coordinator.IsBusy);

        scanner.Hold.SetResult();
        await first.Session!.Completion.WithTimeout();
        Assert.False(coordinator.IsBusy);
        var third = coordinator.TryStart(ScanRequest.Custom([_fx.Files]));
        Assert.True(third.Started);
        await third.Session!.Completion.WithTimeout();
    }

    [Fact]
    public async Task SesionDetenida_NoEnviaEventosNiMarcaTerminadaLaSiguiente()
    {
        _fx.CreateMany(200);
        var slow = new FakeScanner(_ => new ScanReply.Infected("Test.Sig"), TimeSpan.FromMilliseconds(5));
        var fast = new FakeScanner();
        var useSlow = true;
        var captureSecond = false;
        var coordinator = new ScanCoordinator(() => _fx.Env(scanner: useSlow ? slow : fast));
        var foreign = 0;
        Guid secondId = Guid.Empty;
        var finishedSecond = new List<ScanResult>();
        void Check(Guid id)
        {
            if (secondId != Guid.Empty && id != secondId)
            {
                Interlocked.Increment(ref foreign);
            }
        }
        // El id se toma al iniciar (antes de que la sesión emita nada).
        coordinator.SessionStarted += (_, s) => { if (captureSecond) secondId = s.Id; };
        coordinator.ProgressChanged += (_, p) => Check(p.SessionId);
        coordinator.StateChanged += (_, s) => Check(s.SessionId);
        coordinator.ThreatDetected += (_, d) => Check(d.SessionId);
        coordinator.Finished += (_, r) => { if (r.Id == secondId) lock (finishedSecond) finishedSecond.Add(r); };

        var first = coordinator.TryStart(ScanRequest.Custom([_fx.Files])).Session!;
        await Wait.UntilAsync(() => slow.Calls >= 10);
        first.Cancel();
        // Deja salir un evento que ya estuviera en vuelo justo al cancelar.
        await Task.Delay(20);
        // Mientras la primera se detiene ya se puede iniciar otra.
        useSlow = false;
        captureSecond = true;
        var start = coordinator.TryStart(ScanRequest.Custom([_fx.Files]));
        Assert.True(start.Started);
        Assert.Equal(secondId, start.Session!.Id);

        var firstResult = await first.Completion.WithTimeout();
        var secondResult = await start.Session.Completion.WithTimeout();
        await Task.Delay(100);

        Assert.Equal(ScanState.Cancelled, firstResult.State);
        Assert.Equal(ScanState.Completed, secondResult.State);
        Assert.Equal(200, secondResult.FilesScanned);
        Assert.Equal(0, foreign);
        Assert.Single(finishedSecond);
        var finished = _fx.History.Recent(10).Where(e => e.Kind == HistoryKind.ScanFinished).ToList();
        Assert.Contains(finished, e => e.Status == HistoryStatus.Cancelled && e.Details["sessionId"] == first.Id.ToString("D"));
        Assert.Contains(finished, e => e.Status == HistoryStatus.Success && e.Details["sessionId"] == secondId.ToString("D"));
        Assert.Equal(2, finished.Count);
    }
}
