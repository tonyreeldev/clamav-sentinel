using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests;

public class ClamdOwnershipVerifierTests
{
    [Fact]
    public void Windows_EncuentraAlDuenoDelPuertoEnEscucha()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Solo Windows.
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            Assert.Contains(Environment.ProcessId, WindowsClamdOwnershipVerifier.FindListeningOwnerPids(port));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Windows_ConfiaSoloSiRutaYPuertoCoinciden()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        try
        {
            var port = ((IPEndPoint)listener.LocalEndpoint).Port;
            var self = Process.GetCurrentProcess().MainModule!.FileName;
            var verifier = new WindowsClamdOwnershipVerifier();
            var record = new ClamdInstanceRecord(Environment.ProcessId, ClamdEndpoint.Tcp(port), self, DateTimeOffset.Now);

            // Este proceso "es" el clamd esperado y escucha en el puerto: confiable.
            Assert.True(verifier.IsTrusted(record, self, Path.GetTempPath()));
            // Otra ruta esperada: no.
            Assert.False(verifier.IsTrusted(record, @"C:\Program Files\ClamAV\clamd.exe", Path.GetTempPath()));
            // Otro puerto (nadie de este PID escucha ahí): no.
            var other = record with { Endpoint = ClamdEndpoint.Tcp(ClamdManager.GetFreeLoopbackPort()) };
            Assert.False(verifier.IsTrusted(other, self, Path.GetTempPath()));
            // PID inexistente: no.
            Assert.False(verifier.IsTrusted(record with { Pid = int.MaxValue - 1 }, self, Path.GetTempPath()));
        }
        finally
        {
            listener.Stop();
        }
    }

    [Fact]
    public void Windows_RutaDelProcesoActual()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        Assert.Equal(
            Process.GetCurrentProcess().MainModule!.FileName,
            WindowsClamdOwnershipVerifier.GetProcessImagePath(Environment.ProcessId),
            ignoreCase: true);
    }

    [Fact]
    public void Defaults_CarpetasAbsolutas()
    {
        var dirs = PlatformDefaults.ClamAvCandidateDirectories();
        Assert.NotEmpty(dirs);
        Assert.All(dirs, d => Assert.True(Path.IsPathFullyQualified(d)));
        if (OperatingSystem.IsWindows())
        {
            // Primero el ClamAV incluido junto a la app; después el MSI oficial.
            Assert.Equal(Path.Combine(AppContext.BaseDirectory, PlatformDefaults.BundledClamAvFolder), dirs[0]);
            Assert.All(dirs.Skip(1), d => Assert.EndsWith(@"\ClamAV", d));
        }
        if (OperatingSystem.IsMacOS())
        {
            Assert.Contains("/opt/homebrew/sbin", dirs);
        }
        Assert.NotNull(PlatformDefaults.CreateClamdOwnershipVerifier());
        Assert.NotNull(PlatformDefaults.CreateClamAvLocator());
    }
}
