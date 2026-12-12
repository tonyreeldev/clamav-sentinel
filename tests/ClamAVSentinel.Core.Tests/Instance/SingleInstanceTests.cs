using System.IO.Pipes;
using System.Net.Sockets;
using System.Text;
using System.Threading.Channels;
using ClamAVSentinel.Core.Instance;
using ClamAVSentinel.Core.Paths;

namespace ClamAVSentinel.Core.Tests.Instance;

public sealed class SingleInstanceTests : IDisposable
{
    private static readonly TimeSpan Wait = TimeSpan.FromSeconds(10);

    // En macOS sun_path admite 104 bytes y la carpeta temporal ya es larga: se usa /tmp con un nombre corto.
    private readonly string _dir = OperatingSystem.IsWindows()
        ? Path.Combine(Path.GetTempPath(), "clamav-sentinel-tests", Guid.NewGuid().ToString("N"))
        : Path.Combine("/tmp", "cs-" + Guid.NewGuid().ToString("N")[..8]);

    private readonly string _name = "cs-test-" + Guid.NewGuid().ToString("N");

    public void Dispose()
    {
        try
        {
            if (Directory.Exists(_dir))
                Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
            // Restos temporales no afectan a otras pruebas.
        }
    }

    private SingleInstance Create() => new(_name, _dir);

    private static Channel<InstanceCommand> Collect(SingleInstance instance)
    {
        var channel = Channel.CreateUnbounded<InstanceCommand>();
        instance.CommandReceived += c => channel.Writer.TryWrite(c);
        return channel;
    }

    [Fact]
    public async Task SecondInstance_DeliversAllKinds_AndFirstReceivesThem()
    {
        await using var first = Create();
        await using var second = Create();
        var received = Collect(first);

        Assert.True(first.TryAcquire());
        Assert.True(first.IsPrimary);
        Assert.False(second.TryAcquire());
        Assert.False(second.IsPrimary);

        var commands = new[]
        {
            InstanceCommand.Show(),
            InstanceCommand.ScanScheduled(Guid.NewGuid()),
            InstanceCommand.ScanPaths([Path.Combine(_dir, "Mis documentos", "canción ñandú.mp3"), "/Users/José/Área de trabajo"]),
        };

        foreach (var command in commands)
        {
            Assert.True(await second.SendAsync(command, Wait));
            var got = await received.Reader.ReadAsync().AsTask().WaitAsync(Wait);
            Assert.Equal(command, got);
        }
    }

    [Fact]
    public async Task MalformedMessages_AreIgnored_AndServerKeepsWorking()
    {
        await using var first = Create();
        await using var second = Create();
        var received = Collect(first);
        Assert.True(first.TryAcquire());

        Assert.Equal("invalid", await SendRawAsync(first, "no es json\n"));
        Assert.Equal("invalid", await SendRawAsync(first, """{"kind":"format-disk"}""" + "\n"));
        Assert.Equal("invalid", await SendRawAsync(first, """{"kind":"scan-paths","paths":[]}""" + "\n"));
        // Mensaje por encima del tope: se deja de leer y se rechaza (la respuesta puede perderse si el servidor corta
        // con datos sin leer, así que solo se exige que no sea "ok").
        Assert.NotEqual("ok", await SendRawAsync(first, new string('x', InstanceCommand.MaxMessageBytes + 10) + "\n"));
        // Conexión que se cierra sin escribir nada.
        Assert.Null(await SendRawAsync(first, ""));

        Assert.True(await second.SendAsync(InstanceCommand.Show(), Wait));
        Assert.Equal(InstanceCommand.Show(), await received.Reader.ReadAsync().AsTask().WaitAsync(Wait));
        Assert.False(received.Reader.TryRead(out _));
    }

    [Fact]
    public async Task HandlerException_DoesNotBreakTheServer()
    {
        await using var first = Create();
        await using var second = Create();
        first.CommandReceived += _ => throw new InvalidOperationException("fallo del manejador");
        var received = Collect(first);
        Assert.True(first.TryAcquire());

        Assert.True(await second.SendAsync(InstanceCommand.Show(), Wait));
        Assert.True(await second.SendAsync(InstanceCommand.Show(), Wait));
        await received.Reader.ReadAsync().AsTask().WaitAsync(Wait);
        await received.Reader.ReadAsync().AsTask().WaitAsync(Wait);
    }

    [Fact]
    public async Task SendAsync_WithoutServer_ReturnsFalseAfterTimeout()
    {
        await using var lonely = Create();
        var started = DateTime.UtcNow;

        Assert.False(await lonely.SendAsync(InstanceCommand.Show(), TimeSpan.FromMilliseconds(500)));
        Assert.True(DateTime.UtcNow - started < TimeSpan.FromSeconds(5));
    }

    [Fact]
    public async Task AfterDisposingFirst_AnotherCanAcquire_AndOldServerIsGone()
    {
        var first = Create();
        Assert.True(first.TryAcquire());
        await first.DisposeAsync();
        await first.DisposeAsync(); // Idempotente.

        await using var probe = Create();
        Assert.False(await probe.SendAsync(InstanceCommand.Show(), TimeSpan.FromMilliseconds(500)));

        await using var next = Create();
        await using var sender = Create();
        var received = Collect(next);
        Assert.True(next.TryAcquire());
        Assert.True(await sender.SendAsync(InstanceCommand.Show(), Wait));
        Assert.Equal(InstanceCommand.Show(), await received.Reader.ReadAsync().AsTask().WaitAsync(Wait));
    }

    [Fact]
    public async Task TryAcquire_TwiceOnPrimary_ReturnsTrue()
    {
        await using var first = Create();
        Assert.True(first.TryAcquire());
        Assert.True(first.TryAcquire());
    }

    [Fact]
    public async Task TryAcquire_AfterDispose_Throws()
    {
        var instance = Create();
        await instance.DisposeAsync();
        Assert.Throws<ObjectDisposedException>(() => instance.TryAcquire());
    }

    [Fact]
    public async Task DifferentNames_DoNotInterfere()
    {
        await using var a = new SingleInstance(_name + "-a", _dir);
        await using var b = new SingleInstance(_name + "-b", _dir);
        Assert.True(a.TryAcquire());
        Assert.True(b.TryAcquire());
    }

    [Theory]
    [InlineData("con espacio")]
    [InlineData("barra/no")]
    [InlineData(@"barra\no")]
    [InlineData("tílde")]
    public void Constructor_RejectsUnsafeNames(string name) =>
        Assert.Throws<ArgumentException>(() => new SingleInstance(name, _dir));

    [Fact]
    public void DefaultChannelName_IsStableAndDiffersByRoot()
    {
        var a = SingleInstance.DefaultChannelName(new AppPaths(Path.Combine(_dir, "a")));
        var b = SingleInstance.DefaultChannelName(new AppPaths(Path.Combine(_dir, "b")));

        Assert.Equal(a, SingleInstance.DefaultChannelName(new AppPaths(Path.Combine(_dir, "a"))));
        Assert.NotEqual(a, b);
        Assert.Matches("^ClamAVSentinel-[0-9a-f]{8}$", a);

        var paths = new AppPaths(_dir);
        var instance = SingleInstance.ForCurrentUser(paths);
        Assert.Equal(SingleInstance.DefaultChannelName(paths), instance.ChannelName);
        Assert.Equal(paths.Root, instance.RuntimeDirectory);
    }

    [Fact]
    public async Task Unix_SocketHasMode600_OrphanIsReplaced_AndRemovedOnDispose()
    {
        if (OperatingSystem.IsWindows())
            return; // Solo aplica al socket Unix (macOS y Linux).

        Directory.CreateDirectory(_dir);
        await using (var first = Create())
        {
            // Socket huérfano de un cierre brusco.
            File.WriteAllText(first.SocketPath, "huérfano");

            Assert.True(first.TryAcquire());
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(first.SocketPath));
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(first.LockFilePath));

            await using var second = Create();
            Assert.True(await second.SendAsync(InstanceCommand.Show(), Wait));
        }

        Assert.False(File.Exists(Path.Combine(_dir, _name + ".sock")));
    }

    /// <summary>Envía bytes tal cual al canal y devuelve la respuesta (null si no hubo).</summary>
    private static async Task<string?> SendRawAsync(SingleInstance target, string raw)
    {
        using var cts = new CancellationTokenSource(Wait);
        Stream stream;
        if (OperatingSystem.IsWindows())
        {
            var pipe = new NamedPipeClientStream(".", target.ChannelName, PipeDirection.InOut,
                PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await pipe.ConnectAsync(cts.Token);
            stream = pipe;
        }
        else
        {
            var socket = new Socket(AddressFamily.Unix, SocketType.Stream, ProtocolType.Unspecified);
            await socket.ConnectAsync(new UnixDomainSocketEndPoint(target.SocketPath), cts.Token);
            stream = new NetworkStream(socket, ownsSocket: true);
        }

        await using (stream)
        {
            try
            {
                if (raw.Length > 0)
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes(raw), cts.Token);
                    await stream.FlushAsync(cts.Token);
                }
                else if (stream is NetworkStream ns)
                {
                    ns.Socket.Shutdown(SocketShutdown.Send);
                }
                else
                {
                    return null; // Pipe: cerrar sin escribir.
                }
            }
            catch (IOException)
            {
                // El servidor pudo cortar al pasar el tope antes de leerlo todo.
            }

            try
            {
                return await SingleInstance.ReadLineAsync(stream, 64, cts.Token);
            }
            catch (IOException)
            {
                return null;
            }
        }
    }
}
