using System.Net;
using System.Net.Sockets;
using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ClamdClientTests
{
    [Fact]
    public async Task Ping_Version_Scan_ConProtocoloZ()
    {
        using var server = new FakeClamdServer(cmd => cmd switch
        {
            "zPING" => "PONG",
            "zVERSION" => "ClamAV 1.4.1/27482/Fri Dec 11 08:26:31 2026",
            _ when cmd.StartsWith("zSCAN ", StringComparison.Ordinal) && cmd.EndsWith("eicar.com", StringComparison.Ordinal)
                => cmd["zSCAN ".Length..] + ": Eicar-Signature FOUND",
            _ when cmd.StartsWith("zSCAN ", StringComparison.Ordinal) => cmd["zSCAN ".Length..] + ": OK",
            _ => null,
        });
        var client = new ClamdClient(ClamdEndpoint.Tcp(server.Port));

        Assert.True(await client.PingAsync());
        Assert.Equal("ClamAV 1.4.1/27482/Fri Dec 11 08:26:31 2026", await client.VersionAsync());
        Assert.IsType<ScanReply.Clean>(await client.ScanAsync(@"C:\a: b\limpio.txt"));
        var infected = Assert.IsType<ScanReply.Infected>(await client.ScanAsync(@"C:\a: b\eicar.com"));
        Assert.Equal("Eicar-Signature", infected.Signature);
        Assert.Contains(@"zSCAN C:\a: b\limpio.txt", server.Commands);
    }

    [Fact]
    public async Task Ping_SinServidor_DevuelveFalse()
    {
        // Puerto libre en este momento: nadie escucha.
        var port = ClamdManager.GetFreeLoopbackPort();
        Assert.False(await new ClamdClient(ClamdEndpoint.Tcp(port), TimeSpan.FromSeconds(2)).PingAsync());
    }

    [Fact]
    public async Task ServidorMudo_LanzaTimeout()
    {
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var client = new ClamdClient(ClamdEndpoint.Tcp(port), TimeSpan.FromMilliseconds(500));
            await Assert.ThrowsAsync<TimeoutException>(() => client.VersionAsync());
            Assert.False(await client.PingAsync());
        }
        finally
        {
            listener.Stop();
        }
    }
}
