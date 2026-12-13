using System.Net;
using System.Net.Sockets;
using System.Text;

namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>
/// Cliente de clamd con el protocolo "z": comando y respuesta terminan en NUL, así las rutas con saltos de línea
/// no rompen el formato. Una conexión por comando (clamd la cierra al responder).
/// </summary>
public sealed class ClamdClient
{
    private static readonly Encoding LossyUtf8 = new UTF8Encoding(false, false);

    public ClamdClient(ClamdEndpoint endpoint, TimeSpan? commandTimeout = null, TimeSpan? scanTimeout = null)
    {
        Endpoint = endpoint;
        CommandTimeout = commandTimeout ?? TimeSpan.FromSeconds(10);
        // Un archivo grande (hasta MaxScanSize) puede tardar minutos.
        ScanTimeout = scanTimeout ?? TimeSpan.FromMinutes(15);
    }

    public ClamdEndpoint Endpoint { get; }

    public TimeSpan CommandTimeout { get; }

    public TimeSpan ScanTimeout { get; }

    /// <summary>true si clamd respondió PONG; false si no hay nadie, no respondió a tiempo o respondió otra cosa.</summary>
    public async Task<bool> PingAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var reply = await SendCommandAsync("PING", CommandTimeout, cancellationToken).ConfigureAwait(false);
            return reply.Trim() == "PONG";
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Ej.: "ClamAV 1.4.1/27482/Fri Dec 11 08:26:31 2026".</summary>
    public async Task<string> VersionAsync(CancellationToken cancellationToken = default) =>
        (await SendCommandAsync("VERSION", CommandTimeout, cancellationToken).ConfigureAwait(false)).Trim();

    /// <summary>Escanea un archivo (ruta absoluta) con SCAN.</summary>
    public async Task<ScanReply> ScanAsync(string path, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        if (path.Contains('\0'))
        {
            throw new ArgumentException("La ruta no puede contener NUL.", nameof(path));
        }
        var reply = await SendCommandAsync("SCAN " + path, ScanTimeout, cancellationToken).ConfigureAwait(false);
        return ClamdReplyParser.Parse(reply, path);
    }

    /// <summary>Pide a clamd que vuelva a cargar las firmas (sin detenerse); responde "RELOADING".</summary>
    public async Task<bool> ReloadAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var reply = await SendCommandAsync("RELOAD", CommandTimeout, cancellationToken).ConfigureAwait(false);
            return reply.Trim() == "RELOADING";
        }
        catch (Exception ex) when (ex is SocketException or IOException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Pide a clamd que termine; no hay respuesta (cierra la conexión).</summary>
    public Task ShutdownAsync(CancellationToken cancellationToken = default) =>
        SendCommandAsync("SHUTDOWN", CommandTimeout, cancellationToken);

    /// <summary>Envía "z&lt;comando&gt;\0" y lee hasta NUL o fin de conexión. Lanza TimeoutException si vence.</summary>
    internal async Task<string> SendCommandAsync(string command, TimeSpan timeout, CancellationToken cancellationToken)
    {
        using var timeoutCts = new CancellationTokenSource(timeout);
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, timeoutCts.Token);
        var token = linked.Token;

        try
        {
            using var socket = CreateSocket(out var endPoint);
            await socket.ConnectAsync(endPoint, token).ConfigureAwait(false);

            var payload = LossyUtf8.GetBytes("z" + command + "\0");
            var sent = 0;
            while (sent < payload.Length)
            {
                sent += await socket.SendAsync(payload.AsMemory(sent), SocketFlags.None, token).ConfigureAwait(false);
            }

            using var buffer = new MemoryStream();
            var chunk = new byte[4096];
            while (true)
            {
                var read = await socket.ReceiveAsync(chunk.AsMemory(), SocketFlags.None, token).ConfigureAwait(false);
                if (read == 0)
                {
                    break;
                }
                var nul = Array.IndexOf(chunk, (byte)0, 0, read);
                buffer.Write(chunk, 0, nul >= 0 ? nul : read);
                if (nul >= 0)
                {
                    break;
                }
                if (buffer.Length > 1024 * 1024)
                {
                    throw new IOException("Respuesta de clamd demasiado larga.");
                }
            }
            return LossyUtf8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length);
        }
        catch (OperationCanceledException) when (timeoutCts.IsCancellationRequested && !cancellationToken.IsCancellationRequested)
        {
            throw new TimeoutException($"clamd ({Endpoint}) no respondió a {command.Split(' ')[0]} en {timeout.TotalSeconds:0} s.");
        }
    }

    private Socket CreateSocket(out EndPoint endPoint)
    {
        switch (Endpoint)
        {
            case TcpClamdEndpoint tcp:
                endPoint = new IPEndPoint(IPAddress.Loopback, tcp.Port);
                return new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp) { NoDelay = true };
            case UnixSocketClamdEndpoint unix:
                endPoint = new UnixDomainSocketEndPoint(unix.Path);
                return new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            default:
                throw new NotSupportedException($"Endpoint no soportado: {Endpoint}");
        }
    }
}
