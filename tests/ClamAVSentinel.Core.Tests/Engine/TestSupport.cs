using System.Net;
using System.Net.Sockets;
using System.Text;
using ClamAVSentinel.Core.Engine;

namespace ClamAVSentinel.Core.Tests.Engine;

/// <summary>Carpeta temporal que se borra al terminar.</summary>
internal sealed class TempDir : IDisposable
{
    public TempDir()
    {
        Path = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "cas-tests-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path);
    }

    public string Path { get; }

    public string Sub(string name)
    {
        var p = System.IO.Path.Combine(Path, name);
        Directory.CreateDirectory(p);
        return p;
    }

    /// <summary>Crea un archivo "ejecutable" vacío.</summary>
    public static string Touch(string dir, string name)
    {
        var p = System.IO.Path.Combine(dir, name);
        File.WriteAllText(p, "");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(p, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
        return p;
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path, recursive: true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}

/// <summary>Comandos del sistema por ruta absoluta, según el SO.</summary>
internal static class Shell
{
    public static string Path => OperatingSystem.IsWindows()
        ? System.IO.Path.Combine(Environment.SystemDirectory, "cmd.exe")
        : "/bin/sh";

    /// <summary>Proceso que dura ~30 s y tiene un hijo (para probar que se mata el árbol).</summary>
    public static IReadOnlyList<string> LongRunningArgs => OperatingSystem.IsWindows()
        ? ["/c", "ping", "-n", "30", "127.0.0.1"]
        : ["-c", "sleep 30"];

    /// <summary>Escribe un mensaje en stderr y sale con el código dado.</summary>
    public static IReadOnlyList<string> FailArgs(string message, int code) => OperatingSystem.IsWindows()
        ? ["/c", "echo", message, "1>&2", "&", "exit", code.ToString(System.Globalization.CultureInfo.InvariantCulture)]
        : ["-c", $"echo {message} >&2; exit {code}"];

    public static IReadOnlyList<string> EchoArgs(string message) => OperatingSystem.IsWindows()
        ? ["/c", "echo", message]
        : ["-c", $"echo {message}"];
}

/// <summary>Servidor TCP falso que habla el protocolo "z" de clamd.</summary>
internal sealed class FakeClamdServer : IDisposable
{
    private readonly TcpListener _listener = new(IPAddress.Loopback, 0);
    private readonly Func<string, string?> _respond;
    private readonly CancellationTokenSource _cts = new();
    private int _connections;

    public FakeClamdServer(Func<string, string?>? respond = null)
    {
        _respond = respond ?? (cmd => cmd == "zPING" ? "PONG" : null);
        _listener.Start();
        _ = AcceptLoopAsync();
    }

    public int Port => ((IPEndPoint)_listener.LocalEndpoint).Port;

    public int Connections => Volatile.Read(ref _connections);

    public List<string> Commands { get; } = [];

    private async Task AcceptLoopAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            TcpClient client;
            try
            {
                client = await _listener.AcceptTcpClientAsync(_cts.Token);
            }
            catch (Exception)
            {
                return;
            }
            Interlocked.Increment(ref _connections);
            _ = HandleAsync(client);
        }
    }

    private async Task HandleAsync(TcpClient client)
    {
        using (client)
        {
            try
            {
                var stream = client.GetStream();
                var buffer = new List<byte>();
                var one = new byte[1];
                while (await stream.ReadAsync(one, _cts.Token) == 1 && one[0] != 0)
                {
                    buffer.Add(one[0]);
                }
                var cmd = Encoding.UTF8.GetString(buffer.ToArray());
                lock (Commands)
                {
                    Commands.Add(cmd);
                }
                var reply = _respond(cmd);
                if (reply is not null)
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(reply + "\0"), _cts.Token);
                }
            }
            catch (Exception)
            {
            }
        }
    }

    public void Dispose()
    {
        _cts.Cancel();
        _listener.Stop();
        _cts.Dispose();
    }
}

/// <summary>Runner falso: registra las llamadas y simula procesos.</summary>
internal sealed class FakeProcessRunner : IProcessRunner
{
    public int StartCount;
    public int RunCount;
    public List<ProcessRequest> Requests { get; } = [];
    public FakeRunningProcess? LastProcess { get; private set; }
    public Func<ProcessRequest, CancellationToken, Task<ProcessResult>>? OnRun { get; set; }

    public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default)
    {
        Interlocked.Increment(ref RunCount);
        lock (Requests)
        {
            Requests.Add(request);
        }
        return OnRun?.Invoke(request, cancellationToken) ?? Task.FromResult(new ProcessResult(0, false, false));
    }

    public IRunningProcess Start(ProcessRequest request)
    {
        Interlocked.Increment(ref StartCount);
        lock (Requests)
        {
            Requests.Add(request);
        }
        LastProcess = new FakeRunningProcess();
        return LastProcess;
    }
}

internal sealed class FakeRunningProcess : IRunningProcess
{
    private readonly TaskCompletionSource<int> _exit = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public int Id => 424242;
    public bool Killed { get; private set; }
    public bool HasExited => _exit.Task.IsCompleted;
    public int? ExitCode => _exit.Task.IsCompleted ? _exit.Task.Result : null;

    public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) => _exit.Task.WaitAsync(cancellationToken);

    public void Kill()
    {
        Killed = true;
        _exit.TrySetResult(-1);
    }

    public void Exit(int code) => _exit.TrySetResult(code);

    public void Dispose()
    {
    }
}
