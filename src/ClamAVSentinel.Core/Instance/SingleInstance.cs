using System.IO.Pipes;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text;
using ClamAVSentinel.Core.Paths;

namespace ClamAVSentinel.Core.Instance;

/// <summary>
/// Instancia única por usuario y canal local entre instancias (plan etapa 2, tarea 4).
/// <para>
/// <b>Bloqueo.</b> En Windows, un <see cref="Mutex"/> con nombre <c>Local\&lt;canal&gt;-&lt;SID&gt;</c>: gana quien lo crea
/// (<c>createdNew</c>) y lo conserva mientras tenga el identificador abierto. No se usa la propiedad del mutex
/// (<c>WaitOne</c>) porque es reentrante en el mismo hilo y exige liberarlo desde el hilo que lo tomó, lo que no encaja con
/// código asíncrono. En macOS y Linux se usa un archivo de bloqueo <c>&lt;canal&gt;.lock</c> (permisos 600) abierto con
/// <see cref="FileShare.None"/>, que .NET traduce a <c>flock(LOCK_EX | LOCK_NB)</c>: el mutex con nombre de .NET en Unix
/// queda limitado a la sesión del proceso (<c>getsid</c>), y una app abierta desde el Finder y otra desde la terminal no
/// se verían. El archivo vive en la carpeta de datos (ya es por usuario) y el sistema suelta el bloqueo si el proceso
/// muere. El archivo no se borra al salir: borrarlo con el bloqueo tomado permitiría a otra instancia bloquear un archivo
/// nuevo y tener dos ganadoras.
/// </para>
/// <para>
/// <b>Canal.</b> La instancia que gana abre un servidor: <i>named pipe</i> <c>&lt;canal&gt;</c> con
/// <see cref="PipeOptions.CurrentUserOnly"/> en Windows y socket Unix <c>&lt;canal&gt;.sock</c> con permisos 600 en la
/// carpeta de datos en macOS y Linux (si quedó uno huérfano de un cierre brusco se borra al arrancar). Cada conexión
/// lleva una línea JSON (<see cref="InstanceCommand"/>) y recibe <c>ok</c> si se entregó o <c>invalid</c> si se descartó.
/// </para>
/// </summary>
public sealed class SingleInstance : IAsyncDisposable
{
    /// <summary>Espera por defecto de <see cref="SendAsync"/>.</summary>
    public static readonly TimeSpan DefaultSendTimeout = TimeSpan.FromSeconds(3);

    /// <summary>Tiempo máximo que el servidor espera la línea de una conexión antes de cerrarla.</summary>
    internal static readonly TimeSpan ServerReadTimeout = TimeSpan.FromSeconds(5);

    /// <summary>Tope de sun_path en macOS (104 con el nulo final); Linux admite 108.</summary>
    private const int MaxUnixSocketPathBytes = 103;

    private const string ReplyOk = "ok";
    private const string ReplyInvalid = "invalid";

    private readonly object _gate = new();
    private Mutex? _mutex;
    private FileStream? _lockFile;
    private Socket? _listener;
    private CancellationTokenSource? _serverCts;
    private Task? _serverLoop;
    private bool _disposed;

    /// <param name="channelName">Nombre del canal y del bloqueo; letras, dígitos, punto, guion y guion bajo.</param>
    /// <param name="runtimeDirectory">Carpeta del socket y del archivo de bloqueo en macOS y Linux (en Windows no se usa).</param>
    public SingleInstance(string channelName, string runtimeDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(channelName);
        ArgumentException.ThrowIfNullOrWhiteSpace(runtimeDirectory);
        if (channelName.Length > 64 || !channelName.All(IsNameChar))
            throw new ArgumentException("El nombre del canal solo admite letras, dígitos, '.', '-' y '_' (máx. 64).", nameof(channelName));

        ChannelName = channelName;
        RuntimeDirectory = Path.GetFullPath(runtimeDirectory);
    }

    /// <summary>Instancia del usuario actual: canal derivado de <see cref="AppPaths.Root"/> y archivos en esa carpeta.</summary>
    public static SingleInstance ForCurrentUser(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new SingleInstance(DefaultChannelName(paths), paths.Root);
    }

    /// <summary>
    /// <c>ClamAVSentinel-&lt;8 hex&gt;</c> con un hash de la raíz de datos: distinto por usuario (los named pipes de
    /// Windows comparten un espacio de nombres para toda la máquina) y por raíz explícita (modo portátil, pruebas).
    /// </summary>
    public static string DefaultChannelName(AppPaths paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var root = OperatingSystem.IsWindows() ? paths.Root.ToUpperInvariant() : paths.Root;
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(root));
        return $"{AppPaths.FolderName}-{Convert.ToHexStringLower(hash, 0, 4)}";
    }

    public string ChannelName { get; }

    public string RuntimeDirectory { get; }

    /// <summary>Socket Unix (solo macOS y Linux).</summary>
    public string SocketPath => Path.Combine(RuntimeDirectory, ChannelName + ".sock");

    /// <summary>Archivo de bloqueo (solo macOS y Linux).</summary>
    public string LockFilePath => Path.Combine(RuntimeDirectory, ChannelName + ".lock");

    /// <summary>True si esta instancia ganó con <see cref="TryAcquire"/> y atiende el canal.</summary>
    public bool IsPrimary { get; private set; }

    /// <summary>
    /// Orden recibida de otra instancia. Se lanza en un hilo del pool (no en el de la interfaz) y puede solaparse si
    /// llegan varias a la vez; una excepción del manejador no tumba el servidor.
    /// </summary>
    public event Action<InstanceCommand>? CommandReceived;

    /// <summary>
    /// Intenta ser la instancia principal. Si gana, abre el servidor y devuelve true; si otra ya lo es, devuelve false
    /// (entonces se usa <see cref="SendAsync"/>). Llamarla otra vez tras ganar devuelve true sin hacer nada.
    /// </summary>
    public bool TryAcquire()
    {
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (IsPrimary)
                return true;

            if (!AcquireLock())
                return false;

            try
            {
                StartServer();
            }
            catch
            {
                ReleaseLock();
                throw;
            }

            IsPrimary = true;
            return true;
        }
    }

    /// <summary>
    /// Entrega <paramref name="command"/> a la instancia principal y espera su confirmación. Devuelve true si respondió
    /// <c>ok</c>; false si no hay servidor, no contestó dentro de <paramref name="timeout"/> (3 s por defecto) o rechazó el
    /// mensaje. No lanza por fallos del canal.
    /// </summary>
    public async Task<bool> SendAsync(InstanceCommand command, TimeSpan? timeout = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(command);
        using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        cts.CancelAfter(timeout ?? DefaultSendTimeout);
        var payload = Encoding.UTF8.GetBytes(command.ToJson() + "\n");

        try
        {
            await using var stream = await ConnectAsync(cts.Token).ConfigureAwait(false);
            await stream.WriteAsync(payload, cts.Token).ConfigureAwait(false);
            await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            var reply = await ReadLineAsync(stream, 64, cts.Token).ConfigureAwait(false);
            return reply == ReplyOk;
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return false; // Se agotó la espera.
        }
        catch (Exception ex) when (ex is IOException or SocketException or UnauthorizedAccessException or TimeoutException)
        {
            return false;
        }
    }

    /// <summary>Cierra el servidor, borra el socket y libera el bloqueo. Es idempotente.</summary>
    public async ValueTask DisposeAsync()
    {
        Task? loop;
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            loop = _serverLoop;
            _serverCts?.Cancel();
            _listener?.Dispose(); // Desbloquea AcceptAsync en Unix.
        }

        if (loop is not null)
        {
            try
            {
                await loop.ConfigureAwait(false);
            }
            catch (Exception)
            {
                // El bucle ya terminó; cualquier error de cierre no importa aquí.
            }
        }

        lock (_gate)
        {
            if (_listener is not null && !OperatingSystem.IsWindows())
                TryDelete(SocketPath);
            _listener = null;
            _serverCts?.Dispose();
            _serverCts = null;
            ReleaseLock();
            IsPrimary = false;
        }
    }

    // ---- Bloqueo ----

    private bool AcquireLock()
    {
        if (OperatingSystem.IsWindows())
        {
            var mutex = new Mutex(initiallyOwned: false, WindowsMutexName(), out var createdNew);
            if (!createdNew)
            {
                mutex.Dispose();
                return false;
            }

            _mutex = mutex;
            return true;
        }

        Directory.CreateDirectory(RuntimeDirectory);
        try
        {
            _lockFile = new FileStream(LockFilePath, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        }
        catch (IOException)
        {
            return false; // Otra instancia tiene el flock.
        }

        File.SetUnixFileMode(LockFilePath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        return true;
    }

    private void ReleaseLock()
    {
        _mutex?.Dispose();
        _mutex = null;
        _lockFile?.Dispose();
        _lockFile = null;
    }

    private string WindowsMutexName()
    {
        string user;
        if (OperatingSystem.IsWindows())
        {
            using var identity = WindowsIdentity.GetCurrent();
            user = identity.User?.Value ?? Environment.UserName;
        }
        else
        {
            user = Environment.UserName;
        }

        var safeUser = new string(user.Select(c => IsNameChar(c) ? c : '_').ToArray());
        return $@"Local\{ChannelName}-{safeUser}";
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c is '.' or '-' or '_';

    // ---- Servidor ----

    private void StartServer()
    {
        _serverCts = new CancellationTokenSource();
        var token = _serverCts.Token;

        if (OperatingSystem.IsWindows())
        {
            _serverLoop = Task.Run(() => PipeServerLoopAsync(token));
            return;
        }

        var path = SocketPath;
        if (Encoding.UTF8.GetByteCount(path) > MaxUnixSocketPathBytes)
            throw new PathTooLongException($"La ruta del socket supera {MaxUnixSocketPathBytes} bytes: {path}");

        // Tenemos el bloqueo: cualquier socket que exista es huérfano de un cierre brusco.
        TryDelete(path);
        var listener = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
        try
        {
            listener.Bind(new UnixDomainSocketEndPoint(path));
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            listener.Listen(16);
        }
        catch
        {
            listener.Dispose();
            TryDelete(path);
            throw;
        }

        _listener = listener;
        _serverLoop = Task.Run(() => SocketServerLoopAsync(listener, token));
    }

    private async Task PipeServerLoopAsync(CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            NamedPipeServerStream? server = null;
            try
            {
                server = new NamedPipeServerStream(
                    ChannelName,
                    PipeDirection.InOut,
                    NamedPipeServerStream.MaxAllowedServerInstances,
                    PipeTransmissionMode.Byte,
                    PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
                await server.WaitForConnectionAsync(token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                server?.Dispose();
                return;
            }
            catch (IOException)
            {
                // Conexión rota antes de aceptarla: se reintenta con una instancia nueva del pipe.
                server?.Dispose();
                continue;
            }

            // Se atiende aparte para crear enseguida la siguiente instancia del pipe.
            var connection = server;
            _ = Task.Run(() => HandleConnectionAsync(connection, token), CancellationToken.None);
        }
    }

    private async Task SocketServerLoopAsync(Socket listener, CancellationToken token)
    {
        while (!token.IsCancellationRequested)
        {
            Socket client;
            try
            {
                client = await listener.AcceptAsync(token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException)
            {
                if (token.IsCancellationRequested)
                    return;
                continue;
            }

            var stream = new NetworkStream(client, ownsSocket: true);
            _ = Task.Run(() => HandleConnectionAsync(stream, token), CancellationToken.None);
        }
    }

    private async Task HandleConnectionAsync(Stream stream, CancellationToken serverToken)
    {
        await using (stream.ConfigureAwait(false))
        {
            using var cts = CancellationTokenSource.CreateLinkedTokenSource(serverToken);
            cts.CancelAfter(ServerReadTimeout);
            try
            {
                var line = await ReadLineAsync(stream, InstanceCommand.MaxMessageBytes, cts.Token).ConfigureAwait(false);
                var accepted = InstanceCommand.TryParse(line, out var command);
                if (accepted)
                    RaiseCommandReceived(command!);

                var reply = Encoding.UTF8.GetBytes((accepted ? ReplyOk : ReplyInvalid) + "\n");
                await stream.WriteAsync(reply, cts.Token).ConfigureAwait(false);
                await stream.FlushAsync(cts.Token).ConfigureAwait(false);
            }
            catch (Exception ex) when (ex is OperationCanceledException or IOException or SocketException or ObjectDisposedException)
            {
                // Cliente lento, que cortó o servidor cerrándose: se abandona solo esta conexión.
            }
        }
    }

    private void RaiseCommandReceived(InstanceCommand command)
    {
        var handlers = CommandReceived;
        if (handlers is null)
            return;

        foreach (var handler in handlers.GetInvocationList().Cast<Action<InstanceCommand>>())
        {
            try
            {
                handler(command);
            }
            catch (Exception)
            {
                // Un fallo del manejador es asunto de la app; el canal sigue atendiendo.
            }
        }
    }

    // ---- Cliente ----

    private async Task<Stream> ConnectAsync(CancellationToken token)
    {
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", ChannelName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            try
            {
                // Reintenta solo mientras el pipe no exista o esté ocupado, hasta que se cancele.
                await pipe.ConnectAsync(Timeout.Infinite, token).ConfigureAwait(false);
                return pipe;
            }
            catch
            {
                await pipe.DisposeAsync().ConfigureAwait(false);
                throw;
            }
        }

        var endPoint = new UnixDomainSocketEndPoint(SocketPath);
        while (true)
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            try
            {
                await socket.ConnectAsync(endPoint, token).ConfigureAwait(false);
                return new NetworkStream(socket, ownsSocket: true);
            }
            catch (SocketException)
            {
                socket.Dispose();
                // El socket aún no existe (la principal está arrancando) o quedó huérfano: se reintenta hasta el plazo.
                await Task.Delay(100, token).ConfigureAwait(false);
            }
            catch
            {
                socket.Dispose();
                throw;
            }
        }
    }

    // ---- Utilidades ----

    /// <summary>
    /// Lee hasta el primer '\n' (sin incluirlo; también quita un '\r' final). Devuelve null si la conexión se cierra sin
    /// datos o si la línea supera <paramref name="maxBytes"/> (se deja de leer).
    /// </summary>
    internal static async Task<string?> ReadLineAsync(Stream stream, int maxBytes, CancellationToken token)
    {
        var buffer = new byte[Math.Min(maxBytes + 1, 4096)];
        using var line = new MemoryStream();
        while (true)
        {
            var read = await stream.ReadAsync(buffer, token).ConfigureAwait(false);
            if (read == 0)
                break;

            var newline = Array.IndexOf(buffer, (byte)'\n', 0, read);
            line.Write(buffer, 0, newline >= 0 ? newline : read);
            if (line.Length > maxBytes)
                return null;
            if (newline >= 0)
                break;
        }

        if (line.Length == 0)
            return null;

        var text = Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length);
        return text.EndsWith('\r') ? text[..^1] : text;
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Si no se puede borrar, Bind fallará con un error claro.
        }
    }
}
