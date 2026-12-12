using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Core.Scanning;

/// <summary>Analiza un archivo. Separado de clamd para poder probar la sesión con un escáner falso.</summary>
public interface IFileScanner
{
    Task<ScanReply> ScanAsync(string path, CancellationToken cancellationToken = default);
}

/// <summary>Prepara el motor y entrega un escáner por trabajador (cada uno con su conexión).</summary>
public interface IFileScannerProvider
{
    /// <summary>Lanza <see cref="ClamdStartException"/> si el motor no se pudo arrancar (la sesión pasa al plan B).</summary>
    Task<Func<IFileScanner>> PrepareAsync(CancellationToken cancellationToken = default);
}

/// <summary>Escáner sobre clamd (comando SCAN con ruta absoluta).</summary>
public sealed class ClamdFileScanner(ClamdClient client) : IFileScanner
{
    public Task<ScanReply> ScanAsync(string path, CancellationToken cancellationToken = default) =>
        client.ScanAsync(path, cancellationToken);
}

/// <summary>Arranca (o reutiliza) nuestro clamd con <see cref="ClamdManager.EnsureRunningAsync"/>.</summary>
public sealed class ClamdFileScannerProvider(ClamdManager manager, TimeSpan? scanTimeout = null) : IFileScannerProvider
{
    public async Task<Func<IFileScanner>> PrepareAsync(CancellationToken cancellationToken = default)
    {
        var endpoint = await manager.EnsureRunningAsync(cancellationToken).ConfigureAwait(false);
        return () => new ClamdFileScanner(new ClamdClient(endpoint, scanTimeout: scanTimeout));
    }
}
