using System.Text;

namespace ClamAVSentinel.Core.Engine.Signatures;

/// <summary>Resultado de una actualización de firmas.</summary>
public abstract record UpdateResult
{
    public sealed record Updated : UpdateResult;

    public sealed record UpToDate : UpdateResult;

    /// <param name="Reason">Línea de error de freshclam, o "timeout" / "cancelled".</param>
    /// <param name="ExitCode">Código de salida, o null si no llegó a terminar solo.</param>
    public sealed record Failed(string Reason, int? ExitCode) : UpdateResult;
}

/// <summary>
/// Ejecuta freshclam con su freshclam.conf propio. Solo una ejecución a la vez: una segunda llamada concurrente
/// recibe la misma tarea en curso.
/// </summary>
public sealed class FreshclamUpdater
{
    public const string TimeoutReason = "timeout";
    public const string CancelledReason = "cancelled";

    private readonly IProcessRunner _runner;
    private readonly string _freshclamPath;
    private readonly string _databaseDirectory;
    private readonly string _configPath;
    private readonly TimeSpan _timeout;
    private readonly object _lock = new();
    private Task<UpdateResult>? _running;

    public FreshclamUpdater(
        IProcessRunner runner,
        string freshclamPath,
        string databaseDirectory,
        string configPath,
        TimeSpan? timeout = null)
    {
        _runner = runner;
        _freshclamPath = freshclamPath;
        _databaseDirectory = databaseDirectory;
        _configPath = configPath;
        _timeout = timeout ?? TimeSpan.FromMinutes(30);
    }

    /// <summary>Cada línea de salida de freshclam, en vivo (para el log y la pantalla).</summary>
    public event Action<string>? OutputLine;

    public bool IsRunning
    {
        get
        {
            lock (_lock)
            {
                return _running is { IsCompleted: false };
            }
        }
    }

    /// <summary>Crea el freshclam.conf propio si no existe. Nunca lo sobrescribe: el usuario puede agregar proxy o mirror.</summary>
    public string EnsureConfig()
    {
        Directory.CreateDirectory(_databaseDirectory);
        if (File.Exists(_configPath))
        {
            return _configPath;
        }
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(_configPath))!);
        var content = BuildDefaultConfig(_databaseDirectory);
        try
        {
            // CreateNew: si otro proceso lo creó a la vez, se respeta el suyo.
            using var stream = new FileStream(_configPath, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            var bytes = new UTF8Encoding(false).GetBytes(content);
            stream.Write(bytes);
        }
        catch (IOException) when (File.Exists(_configPath))
        {
        }
        return _configPath;
    }

    internal static string BuildDefaultConfig(string databaseDirectory) =>
        "# Generado por ClamAV Sentinel. No se sobrescribe: aquí puede agregar HTTPProxyServer, PrivateMirror, etc.\n"
        + "DatabaseDirectory " + databaseDirectory + "\n"
        + "DatabaseMirror database.clamav.net\n";

    /// <summary>
    /// Actualiza las firmas. Si ya hay una actualización en curso devuelve esa misma tarea; el token de una llamada
    /// posterior solo cancela su espera, no la ejecución compartida.
    /// </summary>
    public Task<UpdateResult> UpdateAsync(CancellationToken cancellationToken = default)
    {
        Task<UpdateResult> task;
        lock (_lock)
        {
            if (_running is { IsCompleted: false } running)
            {
                task = running;
            }
            else
            {
                task = _running = RunAsync(cancellationToken);
                return task;
            }
        }
        return task.WaitAsync(cancellationToken);
    }

    private async Task<UpdateResult> RunAsync(CancellationToken cancellationToken)
    {
        // Salir del lock antes de trabajar.
        await Task.Yield();

        try
        {
            EnsureConfig();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new UpdateResult.Failed(ex.Message, null);
        }

        var lines = new List<string>();
        void OnLine(string line)
        {
            lock (lines)
            {
                lines.Add(line);
            }
            OutputLine?.Invoke(line);
        }

        ProcessResult result;
        try
        {
            result = await _runner.RunAsync(
                new ProcessRequest(_freshclamPath, ["--config-file=" + _configPath, "--stdout"])
                {
                    Timeout = _timeout,
                    OnStdout = OnLine,
                    OnStderr = OnLine,
                },
                cancellationToken).ConfigureAwait(false);
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or IOException or ArgumentException)
        {
            return new UpdateResult.Failed(ex.Message, null);
        }

        string[] snapshot;
        lock (lines)
        {
            snapshot = [.. lines];
        }
        return Interpret(result, snapshot);
    }

    internal static UpdateResult Interpret(ProcessResult result, IReadOnlyList<string> output)
    {
        if (result.TimedOut)
        {
            return new UpdateResult.Failed(TimeoutReason, null);
        }
        if (result.Cancelled)
        {
            return new UpdateResult.Failed(CancelledReason, null);
        }

        switch (result.ExitCode)
        {
            case 0:
                // freshclam moderno devuelve 0 también cuando no había nada nuevo.
                var updated = output.Any(l => l.Contains(" updated (version", StringComparison.OrdinalIgnoreCase));
                var upToDate = output.Any(l => l.Contains("up-to-date", StringComparison.OrdinalIgnoreCase)
                                            || l.Contains("up to date", StringComparison.OrdinalIgnoreCase));
                return !updated && upToDate ? new UpdateResult.UpToDate() : new UpdateResult.Updated();
            case 1:
                return new UpdateResult.UpToDate();
            default:
                return new UpdateResult.Failed(FindReason(output, result.ExitCode), result.ExitCode);
        }
    }

    private static string FindReason(IReadOnlyList<string> output, int exitCode)
    {
        var error = output.LastOrDefault(l => l.TrimStart().StartsWith("ERROR", StringComparison.OrdinalIgnoreCase))
            ?? output.LastOrDefault(l => l.TrimStart().StartsWith("WARNING", StringComparison.OrdinalIgnoreCase))
            ?? output.LastOrDefault(l => !string.IsNullOrWhiteSpace(l));
        return error?.Trim() ?? $"freshclam terminó con código {exitCode}.";
    }
}
