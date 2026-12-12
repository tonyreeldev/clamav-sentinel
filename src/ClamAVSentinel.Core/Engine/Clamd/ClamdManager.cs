using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>Configuración del clamd propio. Las carpetas y límites los pasa quien conoce rutas y ajustes.</summary>
public sealed record ClamdManagerOptions(
    string ClamdPath,
    string WorkDirectory,
    string DatabaseDirectory,
    long MaxFileSizeBytes,
    long MaxScanSizeBytes)
{
    /// <summary>true en macOS/Linux (socket Unix privado); false en Windows (clamd solo admite TCP ahí).</summary>
    public bool UseUnixSocket { get; init; } = !OperatingSystem.IsWindows();

    public int MaxConnections { get; init; } = 4;

    public int MaxThreads { get; init; } = 8;

    /// <summary>Opciones de análisis que en clamd van en clamd.conf (vienen de los ajustes).</summary>
    public bool ScanArchive { get; init; } = true;

    public bool DetectPua { get; init; } = true;

    public bool HeuristicAlerts { get; init; } = true;

    /// <summary>Cargar las firmas lleva tiempo (más de un minuto en equipos lentos).</summary>
    public TimeSpan StartupTimeout { get; init; } = TimeSpan.FromSeconds(180);

    public TimeSpan PollInterval { get; init; } = TimeSpan.FromMilliseconds(500);

    public TimeSpan ShutdownTimeout { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Argumentos de clamd a partir de la ruta del clamd.conf (inyectable para pruebas).</summary>
    public Func<string, IReadOnlyList<string>> BuildArguments { get; init; } =
        static conf => ["--config-file=" + conf];

    public string ConfigPath => Path.Combine(WorkDirectory, "clamd.conf");

    public string InstanceFilePath => Path.Combine(WorkDirectory, "clamd.instance.json");

    public string LogFilePath => Path.Combine(WorkDirectory, "clamd.log");

    public string SocketPath => Path.Combine(WorkDirectory, "clamd.sock");
}

/// <summary>clamd no arrancó: salió antes de tiempo o no respondió a PING.</summary>
public sealed class ClamdStartException(string message, int? exitCode, IReadOnlyList<string> lastOutput)
    : Exception(message)
{
    public int? ExitCode { get; } = exitCode;

    public IReadOnlyList<string> LastOutput { get; } = lastOutput;
}

/// <summary>
/// Arranca, reutiliza y apaga NUESTRO clamd. Solo reutiliza el registrado si el verificador del SO confirma que el
/// PID es nuestro clamd y es dueño del puerto/socket (corrige el puerto fijo 3311 que cualquiera podía ocupar).
/// </summary>
public sealed class ClamdManager : IAsyncDisposable
{
    private const int MaxOutputLines = 40;
    // macOS limita sun_path a 104 bytes (incluido el NUL).
    private const int MaxUnixSocketPathBytes = 103;

    private readonly ClamdManagerOptions _options;
    private readonly IProcessRunner _runner;
    private readonly IClamdOwnershipVerifier _verifier;
    private readonly Func<int> _freePortProvider;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly Queue<string> _lastOutput = new();

    private IRunningProcess? _process;
    private ClamdInstanceRecord? _current;

    public ClamdManager(
        ClamdManagerOptions options,
        IProcessRunner runner,
        IClamdOwnershipVerifier verifier,
        Func<int>? freePortProvider = null)
    {
        _options = options;
        _runner = runner;
        _verifier = verifier;
        _freePortProvider = freePortProvider ?? GetFreeLoopbackPort;
    }

    /// <summary>Endpoint del clamd en uso, o null si no hay.</summary>
    public ClamdEndpoint? CurrentEndpoint => _current?.Endpoint;

    /// <summary>Devuelve el endpoint de un clamd nuestro y vivo; si hace falta lo arranca y espera a que cargue.</summary>
    public async Task<ClamdEndpoint> EnsureRunningAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            // 1. El que arrancamos en esta sesión.
            if (_current is not null && _process is { HasExited: false }
                && await new ClamdClient(_current.Endpoint, TimeSpan.FromSeconds(5)).PingAsync(cancellationToken).ConfigureAwait(false))
            {
                return _current.Endpoint;
            }
            ReleaseProcess();

            // 2. Uno registrado por una sesión anterior, solo si es de confianza.
            if (await TryReuseRecordedAsync(cancellationToken).ConfigureAwait(false) is { } reused)
            {
                _current = reused;
                return reused.Endpoint;
            }

            // 3. Uno nuevo.
            return await StartNewAsync(cancellationToken).ConfigureAwait(false);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>Apaga nuestro clamd (SHUTDOWN y, si es un proceso nuestro de esta sesión, lo mata si no obedece).</summary>
    public async Task ShutdownAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var current = _current;
            if (current is null)
            {
                // Puede quedar uno de una sesión anterior: solo se le habla si es de confianza.
                current = ClamdInstanceFile.TryRead(_options.InstanceFilePath);
                if (current is null || !IsTrusted(current))
                {
                    return;
                }
            }

            try
            {
                await new ClamdClient(current.Endpoint, TimeSpan.FromSeconds(5)).ShutdownAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
            {
                // No respondió: si es nuestro proceso se mata abajo.
            }

            if (_process is not null)
            {
                using var wait = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                wait.CancelAfter(_options.ShutdownTimeout);
                try
                {
                    await _process.WaitForExitAsync(wait.Token).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                {
                    _process.Kill();
                }
            }
            // Uno heredado de otra sesión no se mata: solo se le pidió SHUTDOWN.

            ClamdInstanceFile.Delete(_options.InstanceFilePath);
            ReleaseProcess();
            _current = null;
        }
        finally
        {
            _gate.Release();
        }
    }

    public async ValueTask DisposeAsync()
    {
        await ShutdownAsync().ConfigureAwait(false);
        _gate.Dispose();
    }

    private async Task<ClamdInstanceRecord?> TryReuseRecordedAsync(CancellationToken cancellationToken)
    {
        var recorded = ClamdInstanceFile.TryRead(_options.InstanceFilePath);
        if (recorded is null)
        {
            return null;
        }
        if (!IsTrusted(recorded))
        {
            // No es nuestro (o ya murió): se olvida sin conectarse a lo que esté escuchando.
            ClamdInstanceFile.Delete(_options.InstanceFilePath);
            return null;
        }

        // Es nuestro; puede que aún esté cargando firmas (la app se reinició durante la carga).
        var client = new ClamdClient(recorded.Endpoint, TimeSpan.FromSeconds(2));
        var deadline = DateTime.UtcNow + _options.StartupTimeout;
        while (true)
        {
            if (await client.PingAsync(cancellationToken).ConfigureAwait(false))
            {
                return recorded;
            }
            if (DateTime.UtcNow >= deadline || !IsTrusted(recorded))
            {
                ClamdInstanceFile.Delete(_options.InstanceFilePath);
                return null;
            }
            await Task.Delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
        }
    }

    private bool IsTrusted(ClamdInstanceRecord record) =>
        PathsEqual(record.ClamdPath, _options.ClamdPath)
        && _verifier.IsTrusted(record, _options.ClamdPath, _options.WorkDirectory);

    private async Task<ClamdEndpoint> StartNewAsync(CancellationToken cancellationToken)
    {
        if (!Path.IsPathFullyQualified(_options.ClamdPath) || !File.Exists(_options.ClamdPath))
        {
            throw new ClamdStartException($"No se encontró clamd en '{_options.ClamdPath}'.", null, []);
        }

        PrepareWorkDirectory();
        var endpoint = ChooseEndpoint();
        ClamdConfigWriter.Write(_options.ConfigPath, new ClamdConfigOptions(
            _options.DatabaseDirectory, endpoint, _options.LogFilePath, _options.MaxFileSizeBytes, _options.MaxScanSizeBytes)
        {
            MaxConnections = _options.MaxConnections,
            MaxThreads = _options.MaxThreads,
            ScanArchive = _options.ScanArchive,
            DetectPua = _options.DetectPua,
            HeuristicAlerts = _options.HeuristicAlerts,
        });

        lock (_lastOutput)
        {
            _lastOutput.Clear();
        }
        var process = _runner.Start(new ProcessRequest(_options.ClamdPath, _options.BuildArguments(_options.ConfigPath))
        {
            WorkingDirectory = _options.WorkDirectory,
            OnStdout = RememberOutput,
            OnStderr = RememberOutput,
        });
        _process = process;

        var client = new ClamdClient(endpoint, TimeSpan.FromSeconds(2));
        var deadline = DateTime.UtcNow + _options.StartupTimeout;
        try
        {
            while (true)
            {
                if (process.HasExited)
                {
                    // Dar tiempo a que lleguen las últimas líneas de stderr.
                    try
                    {
                        await process.WaitForExitAsync(cancellationToken).WaitAsync(TimeSpan.FromSeconds(2), cancellationToken).ConfigureAwait(false);
                    }
                    catch (TimeoutException)
                    {
                    }
                    var code = process.ExitCode;
                    throw new ClamdStartException(
                        $"clamd terminó al arrancar (código {code?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "?"}).{FormatOutput()}",
                        code,
                        SnapshotOutput());
                }

                if (await client.PingAsync(cancellationToken).ConfigureAwait(false))
                {
                    var record = new ClamdInstanceRecord(process.Id, endpoint, _options.ClamdPath, DateTimeOffset.Now);
                    ClamdInstanceFile.Write(_options.InstanceFilePath, record);
                    _current = record;
                    return endpoint;
                }

                if (DateTime.UtcNow >= deadline)
                {
                    process.Kill();
                    throw new ClamdStartException(
                        $"clamd no respondió en {_options.StartupTimeout.TotalSeconds:0} s.{FormatOutput()}",
                        null,
                        SnapshotOutput());
                }
                await Task.Delay(_options.PollInterval, cancellationToken).ConfigureAwait(false);
            }
        }
        catch
        {
            // Arranque fallido o cancelado: no dejar un clamd huérfano.
            process.Kill();
            ReleaseProcess();
            _current = null;
            throw;
        }
    }

    private ClamdEndpoint ChooseEndpoint()
    {
        if (!_options.UseUnixSocket)
        {
            return ClamdEndpoint.Tcp(_freePortProvider());
        }

        var socket = _options.SocketPath;
        if (Encoding.UTF8.GetByteCount(socket) > MaxUnixSocketPathBytes)
        {
            throw new ClamdStartException($"La ruta del socket es demasiado larga ({socket}).", null, []);
        }
        // Un socket viejo (de un clamd muerto o ajeno) impediría arrancar.
        try
        {
            File.Delete(socket);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
        return ClamdEndpoint.UnixSocket(socket);
    }

    private void PrepareWorkDirectory()
    {
        if (OperatingSystem.IsWindows())
        {
            Directory.CreateDirectory(_options.WorkDirectory);
        }
        else
        {
            // Carpeta privada (700): el socket vive aquí.
            Directory.CreateDirectory(_options.WorkDirectory, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        Directory.CreateDirectory(_options.DatabaseDirectory);
    }

    private void RememberOutput(string line)
    {
        lock (_lastOutput)
        {
            _lastOutput.Enqueue(line);
            while (_lastOutput.Count > MaxOutputLines)
            {
                _lastOutput.Dequeue();
            }
        }
    }

    private IReadOnlyList<string> SnapshotOutput()
    {
        lock (_lastOutput)
        {
            return _lastOutput.ToArray();
        }
    }

    private string FormatOutput()
    {
        var lines = SnapshotOutput();
        return lines.Count == 0 ? string.Empty : Environment.NewLine + string.Join(Environment.NewLine, lines.TakeLast(10));
    }

    private void ReleaseProcess()
    {
        _process?.Dispose();
        _process = null;
    }

    private static bool PathsEqual(string a, string b)
    {
        var comparison = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return string.Equals(Path.GetFullPath(a), Path.GetFullPath(b), comparison);
    }

    /// <summary>Puerto libre en 127.0.0.1: el SO lo asigna al enlazar el puerto 0; se libera y lo usa clamd.</summary>
    public static int GetFreeLoopbackPort()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            return ((IPEndPoint)listener.LocalEndpoint).Port;
        }
        finally
        {
            listener.Stop();
        }
    }
}
