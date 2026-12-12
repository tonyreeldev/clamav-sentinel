using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Scanning;

/// <summary>Escáner falso: respuesta por ruta, retardo opcional y registro de llamadas.</summary>
internal sealed class FakeScanner : IFileScanner
{
    private readonly Func<string, ScanReply> _reply;
    private readonly TimeSpan _delay;
    private int _calls;
    private int _inFlight;

    public FakeScanner(Func<string, ScanReply>? reply = null, TimeSpan? delay = null)
    {
        _reply = reply ?? (_ => new ScanReply.Clean());
        _delay = delay ?? TimeSpan.Zero;
    }

    public int Calls => Volatile.Read(ref _calls);

    public int InFlight => Volatile.Read(ref _inFlight);

    public List<string> Paths { get; } = [];

    /// <summary>Si se asigna, cada análisis espera a que se complete (para controlar el ritmo).</summary>
    public TaskCompletionSource? Hold { get; set; }

    public async Task<ScanReply> ScanAsync(string path, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref _calls);
        Interlocked.Increment(ref _inFlight);
        lock (Paths)
        {
            Paths.Add(path);
        }
        try
        {
            if (Hold is { } hold)
            {
                await hold.Task.WaitAsync(cancellationToken);
            }
            if (_delay > TimeSpan.Zero)
            {
                await Task.Delay(_delay, cancellationToken);
            }
            return _reply(path);
        }
        finally
        {
            Interlocked.Decrement(ref _inFlight);
        }
    }
}

/// <summary>Proveedor falso: todos los trabajadores comparten el mismo escáner falso (contadores únicos).</summary>
internal sealed class FakeScannerProvider(FakeScanner scanner, Exception? failWith = null) : IFileScannerProvider
{
    public Task<Func<IFileScanner>> PrepareAsync(CancellationToken cancellationToken = default) =>
        failWith is not null
            ? Task.FromException<Func<IFileScanner>>(failWith)
            : Task.FromResult<Func<IFileScanner>>(() => scanner);
}

/// <summary>Carpeta de trabajo con datos, historial y logs para una sesión.</summary>
internal sealed class ScanFixture : IDisposable
{
    private readonly TempDir _temp = new();

    public ScanFixture()
    {
        Data = Path.Combine(_temp.Path, "data");
        Files = Path.Combine(_temp.Path, "files");
        Directory.CreateDirectory(Data);
        Directory.CreateDirectory(Files);
        History = new HistoryStore(Path.Combine(Data, "history"));
    }

    public string Data { get; }

    public string Files { get; }

    public string LogsDir => Path.Combine(Data, "logs");

    public string WorkDir => Path.Combine(Data, "tmp");

    public HistoryStore History { get; }

    public string Create(string relative, int size = 16)
    {
        var path = Path.Combine(Files, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, new byte[size]);
        return path;
    }

    public void CreateMany(int count, string prefix = "f")
    {
        for (var i = 0; i < count; i++)
        {
            Create($"{prefix}{i:D4}.bin");
        }
    }

    public ScanEnvironment Env(AppSettings? settings = null, FakeScanner? scanner = null) =>
        new(settings ?? AppSettings.Default, History, LogsDir, WorkDir)
        {
            Scanners = scanner is null ? null : new FakeScannerProvider(scanner),
            Installation = new ClamAvInstallation(Fake("clamscan"), Fake("clamd"), null, ClamAvSource.KnownLocation),
            ProgressInterval = TimeSpan.FromMilliseconds(1),
        };

    public QuarantineService Quarantine() =>
        new(new QuarantineStore(Path.Combine(Data, "quarantine")), History);

    public ScanSession Custom(ScanEnvironment env, bool recursive = true) =>
        new(ScanRequest.Custom([Files], recursive), env);

    public string Fake(string name) => Path.Combine(Data, "bin", name + (OperatingSystem.IsWindows() ? ".exe" : ""));

    public void Dispose() => _temp.Dispose();
}

internal static class Wait
{
    /// <summary>Espera activa con límite (las pruebas no deben colgarse).</summary>
    public static async Task UntilAsync(Func<bool> condition, int timeoutMs = 10000)
    {
        var deadline = DateTime.UtcNow.AddMilliseconds(timeoutMs);
        while (!condition())
        {
            if (DateTime.UtcNow > deadline)
            {
                throw new TimeoutException("La condición no se cumplió a tiempo.");
            }
            await Task.Delay(10);
        }
    }

    public static Task<ScanResult> WithTimeout(this Task<ScanResult> task, int timeoutMs = 20000) =>
        task.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs));
}
