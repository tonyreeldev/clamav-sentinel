using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scheduling;

public class ScheduleSynchronizerTests
{
    private const string Exe = @"C:\Apps\ClamAVSentinel.exe";

    [Fact]
    public async Task CreaActualizaYBorraHuerfanosYDesactivados()
    {
        var nuevo = new ScheduledScanSettings();
        var existente = new ScheduledScanSettings();
        var desactivado = new ScheduledScanSettings { Enabled = false };
        var huerfano = Guid.NewGuid();
        var backend = new FakeBackend([existente.Id, desactivado.Id, huerfano]);

        var results = await ScheduleSynchronizer.SyncAsync([nuevo, existente, desactivado], backend, Exe);

        Assert.All(results, r => Assert.True(r.Succeeded));
        Assert.Contains(results, r => r.Id == nuevo.Id && r.Operation == ScheduleSyncOperation.Create);
        Assert.Contains(results, r => r.Id == existente.Id && r.Operation == ScheduleSyncOperation.Update);
        Assert.Equivalent(new[] { nuevo.Id, existente.Id }, backend.Created, strict: true);
        Assert.Equivalent(new[] { desactivado.Id, huerfano }, backend.Deleted, strict: true);
    }

    [Fact]
    public async Task Invalido_NoSeRegistraYSiEstabaSeBorra()
    {
        var invalido = new ScheduledScanSettings { Type = ScanType.Custom, Paths = [] };
        var backend = new FakeBackend([invalido.Id]);

        var results = await ScheduleSynchronizer.SyncAsync([invalido], backend, Exe);

        Assert.Contains(results, r => r.Operation == ScheduleSyncOperation.Invalid && !r.Succeeded);
        Assert.Empty(backend.Created);
        Assert.Equal([invalido.Id], backend.Deleted);
    }

    [Fact]
    public async Task SinListaDelSO_CreaPeroNoBorraNada()
    {
        var a = new ScheduledScanSettings();
        var backend = new FakeBackend([Guid.NewGuid()]) { ListFails = true };

        var results = await ScheduleSynchronizer.SyncAsync([a], backend, Exe);

        Assert.Contains(results, r => r.Operation == ScheduleSyncOperation.List && !r.Succeeded);
        Assert.Equal([a.Id], backend.Created);
        Assert.Empty(backend.Deleted);
    }

    [Fact]
    public async Task UnaFallaNoCortaElResto()
    {
        var falla = new ScheduledScanSettings();
        var bien = new ScheduledScanSettings();
        var backend = new FakeBackend([]) { FailCreateFor = falla.Id };

        var results = await ScheduleSynchronizer.SyncAsync([falla, bien], backend, Exe);

        Assert.False(results.Single(r => r.Id == falla.Id).Succeeded);
        Assert.True(results.Single(r => r.Id == bien.Id).Succeeded);
    }

    [Fact]
    public async Task IdsRepetidos_SeRegistranUnaVez()
    {
        var a = new ScheduledScanSettings();
        var backend = new FakeBackend([]);
        await ScheduleSynchronizer.SyncAsync([a, a with { Time = new TimeOnly(9, 0) }], backend, Exe);
        Assert.Equal([a.Id], backend.Created);
    }

    private sealed class FakeBackend(IReadOnlyList<Guid> existing) : ISchedulerBackend
    {
        public bool ListFails { get; init; }

        public Guid? FailCreateFor { get; init; }

        public List<Guid> Created { get; } = [];

        public List<Guid> Deleted { get; } = [];

        public Task<IReadOnlyList<Guid>> ListAsync() =>
            ListFails ? Task.FromException<IReadOnlyList<Guid>>(new SchedulerException("sin lista")) : Task.FromResult(existing);

        public Task CreateOrUpdateAsync(ScheduledScanSettings schedule, string exePath)
        {
            if (schedule.Id == FailCreateFor)
            {
                return Task.FromException(new SchedulerException("falla"));
            }
            Created.Add(schedule.Id);
            return Task.CompletedTask;
        }

        public Task DeleteAsync(Guid id)
        {
            Deleted.Add(id);
            return Task.CompletedTask;
        }
    }
}
