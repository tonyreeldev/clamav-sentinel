namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>Dónde escucha clamd: TCP en 127.0.0.1 (Windows) o socket Unix privado (macOS/Linux).</summary>
public abstract record ClamdEndpoint
{
    public static ClamdEndpoint Tcp(int port) => new TcpClamdEndpoint(port);

    public static ClamdEndpoint UnixSocket(string path) => new UnixSocketClamdEndpoint(path);
}

/// <summary>Siempre en 127.0.0.1: clamd nunca se expone a la red.</summary>
public sealed record TcpClamdEndpoint : ClamdEndpoint
{
    public TcpClamdEndpoint(int port)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(port, 1);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(port, 65535);
        Port = port;
    }

    public int Port { get; }

    public override string ToString() => $"127.0.0.1:{Port}";
}

public sealed record UnixSocketClamdEndpoint : ClamdEndpoint
{
    public UnixSocketClamdEndpoint(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        Path = path;
    }

    public string Path { get; }

    public override string ToString() => Path;
}
