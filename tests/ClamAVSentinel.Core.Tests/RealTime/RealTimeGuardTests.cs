using System.Collections.Concurrent;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using Microsoft.Extensions.Time.Testing;

namespace ClamAVSentinel.Core.Tests.RealTime;

/// <summary>
/// Tiempo real con vigilantes reales sobre una carpeta temporal, escáner falso y reloj falso: la calma, los
/// reintentos y los resúmenes avanzan con <see cref="FakeTimeProvider.Advance"/>, sin esperas largas.
/// </summary>
public sealed class RealTimeGuardTests : IAsyncLifetime
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    private readonly TempDir _dir = new();
    private readonly FakeTimeProvider _time = new(DateTimeOffset.UtcNow);
    private readonly FakeScanner _scanner = new();
    private readonly FakeProvider _provider;
    private readonly HistoryStore _history;
    private readonly RealTimeGuard _guard;
    private readonly string _watched;
    private readonly ConcurrentQueue<RealTimeWarningEventArgs> _warnings = new();
    private readonly ConcurrentQueue<RealTimeThreatEventArgs> _threats = new();

    public RealTimeGuardTests()
    {
        _watched = Path.Combine(_dir.Path, "Descargas");
        Directory.CreateDirectory(_watched);
        _provider = new FakeProvider(_scanner);
        _history = new HistoryStore(Path.Combine(_dir.Path, "history"));
        _guard = new RealTimeGuard(new RealTimeEnvironment(_provider, _history, Path.Combine(_dir.Path, "logs"))
        {
            Time = _time,
        });
        _guard.Warning += (_, e) => _warnings.Enqueue(e);
        _guard.ThreatFound += (_, e) => _threats.Enqueue(e);
    }

    public Task InitializeAsync() => Task.CompletedTask;

    public async Task DisposeAsync()
    {
        await _guard.DisposeAsync();
        _dir.Dispose();
    }

    private RealTimeConfig Config(RealTimeLevel level = RealTimeLevel.Safe, IReadOnlyList<string>? exclusions = null) => new()
    {
        Folders = [_watched],
        Level = level,
        Exclusions = exclusions ?? [],
    };

    private async Task StartActiveAsync(RealTimeConfig? config = null)
    {
        await _guard.StartAsync(config ?? Config());
        await WaitUntil(() => _guard.State == RealTimeState.Active, "el tiempo real no llegó a Activo");
    }

    private string Write(string name, string content = "MZ contenido")
    {
        var path = Path.Combine(_watched, name);
        File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public async Task PausaQueVence_AvisaDelCambioYAnalizaLoPendiente()
    {
        await StartActiveAsync();
        _guard.PauseFor(TimeSpan.FromMinutes(1));
        var path = Write("durante-pausa.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola durante la pausa");
        var changes = 0;
        _guard.StateChanged += (_, e) => { if (e.PausedUntil is null) Interlocked.Increment(ref changes); };

        await AdvanceAsync(TimeSpan.FromMinutes(1));
        await WaitUntil(() => Volatile.Read(ref changes) > 0, "al vencer la pausa no se avisó el cambio de estado");
        Assert.Null(_guard.PausedUntil);
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó lo pendiente al terminar la pausa");
    }

    [Fact]
    public async Task Reiniciar_ConservaLaColaPendiente()
    {
        await StartActiveAsync();
        _guard.PauseFor(TimeSpan.FromHours(1));
        var path = Write("en-cola.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");

        // Un cambio de ajustes reinicia el tiempo real (aquí, otra exclusión que no afecta al archivo).
        await _guard.StartAsync(Config(exclusions: [Path.Combine(_watched, "otra")]));
        await WaitUntil(() => _guard.State == RealTimeState.Active, "no volvió a Activo");
        Assert.True(_guard.IsPending(path), "el reinicio tiró la cola");

        _guard.Resume();
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó el archivo que esperaba");
    }

    [Fact]
    public async Task ArchivoRestaurado_NoVuelveACuarentena()
    {
        await StartActiveAsync();
        var path = Path.Combine(_watched, "falso-positivo.exe");
        _scanner.Replies[path] = new ScanReply.Infected("Prueba.Firma");
        _guard.IgnoreRestored([path]);
        File.WriteAllText(path, "MZ restaurado");
        await Task.Delay(500);
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await Task.Delay(500);
        Assert.Empty(_scanner.Scanned);
        Assert.Empty(_threats);

        // Pasado el margen se vigila otra vez.
        await AdvanceAsync(RealTimeGuard.RestoreGrace);
        File.Delete(path);
        File.WriteAllText(path, "MZ nuevo"); // archivo nuevo (el nivel Seguro no reanaliza al modificar)
        await WaitUntil(() => _guard.IsPending(path), "pasado el margen no volvió a vigilarse");
    }

    [Fact]
    public async Task VariasEscriturasSeguidas_SeAnalizanUnaSolaVez()
    {
        await StartActiveAsync();
        var path = Write("setup.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");

        File.AppendAllText(path, " más");
        File.AppendAllText(path, " y más");
        await Task.Delay(300);
        Assert.Empty(_scanner.Scanned);

        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó tras la calma");
        await Task.Delay(300);
        Assert.Equal([path], _scanner.Scanned);
        Assert.Equal(1, _guard.Counters.Scanned);
    }

    [Fact]
    public async Task ArchivoBloqueado_SeReintentaHastaQueSeLibera()
    {
        await StartActiveAsync();
        var path = Write("bloqueado.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");

        using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
        {
            await AdvanceAsync(TimeSpan.FromSeconds(2));
            await WaitUntil(() => _guard.PendingInfo(path)?.Attempts == 1, "no se programó el reintento");
            Assert.Empty(_scanner.Scanned);
        }

        // Primer reintento al segundo (espera base); el archivo ya está libre.
        await AdvanceAsync(TimeSpan.FromSeconds(1));
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó tras liberarse");
    }

    [Fact]
    public async Task ArchivoBorradoAntesDeAnalizar_SeIgnoraSinError()
    {
        await StartActiveAsync();
        var path = Write("borrado.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");
        File.Delete(path);

        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _guard.Counters.Gone == 1, "no se contó como desaparecido");
        Assert.Empty(_scanner.Scanned);
        Assert.Equal(0, _guard.Counters.Errors);
        Assert.Equal(RealTimeState.Active, _guard.State);
    }

    [Fact]
    public async Task TemporalDeDescarga_SeIgnoraHastaQueSeRenombra()
    {
        await StartActiveAsync();
        var temp = Write("instalador.exe.crdownload");
        await Task.Delay(500);
        Assert.False(_guard.IsPending(temp));

        var final = Path.Combine(_watched, "instalador.exe");
        File.Move(temp, final);
        await WaitUntil(() => _guard.IsPending(final), "el archivo renombrado no entró en cola");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó el archivo final");
        Assert.Equal([final], _scanner.Scanned);
    }

    [Fact]
    public async Task CarpetaExcluida_NoSeVigila()
    {
        var excluded = Path.Combine(_watched, "excluida");
        Directory.CreateDirectory(excluded);
        await StartActiveAsync(Config(exclusions: [excluded]));

        var ignored = Path.Combine(excluded, "nada.exe");
        File.WriteAllText(ignored, "MZ");
        var watched = Write("si.exe");
        await WaitUntil(() => _guard.IsPending(watched), "el archivo no excluido no entró en cola");
        Assert.False(_guard.IsPending(ignored));
    }

    [Fact]
    public async Task DesbordeDelBuffer_ReanalizaSoloLoReciente()
    {
        // Archivos que ya estaban antes de activar: no generan eventos.
        var reciente = Path.Combine(_watched, "reciente.exe");
        var viejo = Path.Combine(_watched, "viejo.exe");
        File.WriteAllText(reciente, "MZ");
        File.WriteAllText(viejo, "MZ");
        var hace1h = _time.GetUtcNow().UtcDateTime.AddHours(-1);
        File.SetCreationTimeUtc(viejo, hace1h);
        File.SetLastWriteTimeUtc(viejo, hace1h);

        await StartActiveAsync();
        _guard.SimulateWatcherError(_watched, new InternalBufferOverflowException());

        await WaitUntil(() => _guard.IsPending(reciente), "no se reencoló el archivo reciente");
        Assert.False(_guard.IsPending(viejo));
        Assert.Contains(_warnings, w => w.Kind == RealTimeWarningKind.BufferOverflow);
        Assert.Equal(RealTimeState.Active, _guard.State);
    }

    [Fact]
    public async Task CarpetaInexistente_DaErrorYActivarReintenta()
    {
        var missing = Path.Combine(_dir.Path, "NoExiste");
        var config = Config() with { Folders = [missing] };

        await _guard.StartAsync(config);
        Assert.Equal(RealTimeState.Error, _guard.State);
        Assert.NotNull(_guard.Reason);
        Assert.Contains(_warnings, w => w.Kind == RealTimeWarningKind.FolderMissing);

        Directory.CreateDirectory(missing);
        await _guard.StartAsync(config);
        await WaitUntil(() => _guard.State == RealTimeState.Active, "activar no reintentó");
        Assert.Equal([missing], _guard.WatchedFolders);
    }

    [Fact]
    public async Task MotorCaido_SigueEncolandoYReintenta()
    {
        _provider.FailuresLeft = 1;
        await _guard.StartAsync(Config());
        await WaitUntil(() => _guard.State == RealTimeState.Error, "el fallo del motor no se reflejó");

        var path = Write("espera.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola con el motor caído");

        await AdvanceAsync(new RealTimeTimings().EngineRetryDelay);
        await WaitUntil(() => _guard.State == RealTimeState.Active, "no se recuperó el motor");
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó tras recuperar el motor");
    }

    [Fact]
    public async Task Deteccion_SinCuarentena_AvisaUnaVezYQuedaEnElHistorial()
    {
        await StartActiveAsync(Config(RealTimeLevel.Safe));
        var path = Write("malo.exe");
        _scanner.Replies[path] = new ScanReply.Infected("Prueba.Firma");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _threats.Count == 1, "no se avisó la amenaza");

        var threat = Assert.Single(_threats);
        Assert.False(threat.Quarantined);
        Assert.Null(threat.Error);
        Assert.Equal("Prueba.Firma", threat.Signature);

        // Otra escritura del mismo archivo (sigue ahí): se reanaliza, pero no se repite el aviso.
        File.AppendAllText(path, "x");
        await WaitUntil(() => _guard.IsPending(path), "la escritura no volvió a encolar");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _scanner.Scanned.Count == 2, "no se reanalizó");
        await Task.Delay(200);
        Assert.Single(_threats);

        var entries = _history.Query(kinds: [HistoryKind.RealtimeDetection]).Entries;
        Assert.Single(entries);
    }

    [Fact]
    public async Task Deteccion_ConCuarentenaPedidaSinServicio_InformaElError()
    {
        // Equilibrado pide cuarentena; el entorno no tiene servicio de cuarentena.
        await StartActiveAsync(Config(RealTimeLevel.Balanced));
        var path = Write("malo.exe");
        _scanner.Replies[path] = new ScanReply.Infected("Prueba.Firma");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _threats.Count == 1, "no se avisó la amenaza");

        var threat = Assert.Single(_threats);
        Assert.False(threat.Quarantined);
        Assert.NotNull(threat.Error);
    }

    [Fact]
    public async Task Apagar_GuardaElResumenDelPeriodo()
    {
        await StartActiveAsync();
        var path = Write("limpio.exe");
        await WaitUntil(() => _guard.IsPending(path), "el archivo no entró en cola");
        await AdvanceAsync(TimeSpan.FromSeconds(2));
        await WaitUntil(() => _scanner.Scanned.Count == 1, "no se analizó");

        await _guard.StopAsync();
        Assert.Equal(RealTimeState.Off, _guard.State);
        var summary = Assert.Single(_history.Query(kinds: [HistoryKind.RealtimeSummary]).Entries);
        Assert.Equal(1, summary.FilesScanned);
        Assert.Equal(HistoryStatus.Success, summary.Status);
    }

    /// <summary>
    /// Deja llegar los avisos que quedan de la última escritura (crear un archivo da Created y luego Changed, y cada
    /// aviso reinicia la calma) y después adelanta el reloj falso.
    /// </summary>
    private async Task AdvanceAsync(TimeSpan by)
    {
        await Task.Delay(300);
        _time.Advance(by);
    }

    private static async Task WaitUntil(Func<bool> condition, string message)
    {
        var deadline = DateTime.UtcNow + Wait;
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                Assert.Fail(message);
            }
            await Task.Delay(20);
        }
    }

    private sealed class FakeScanner : IFileScanner
    {
        private readonly ConcurrentQueue<string> _scanned = new();

        public ConcurrentDictionary<string, ScanReply> Replies { get; } = new(StringComparer.OrdinalIgnoreCase);

        public IReadOnlyList<string> Scanned => _scanned.ToList();

        public Task<ScanReply> ScanAsync(string path, CancellationToken cancellationToken = default)
        {
            _scanned.Enqueue(path);
            return Task.FromResult(Replies.TryGetValue(path, out var reply) ? reply : new ScanReply.Clean());
        }
    }

    private sealed class FakeProvider(IFileScanner scanner) : IFileScannerProvider
    {
        public int FailuresLeft { get; set; }

        public Task<Func<IFileScanner>> PrepareAsync(CancellationToken cancellationToken = default)
        {
            if (FailuresLeft > 0)
            {
                FailuresLeft--;
                throw new IOException("clamd no arrancó (prueba)");
            }
            return Task.FromResult<Func<IFileScanner>>(() => scanner);
        }
    }
}
