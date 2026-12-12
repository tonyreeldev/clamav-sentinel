using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Engine.Clamd;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using Xunit.Abstractions;

namespace ClamAVSentinel.Core.Tests.Scanning;

/// <summary>
/// Integración real con ClamAV. Solo con CLAMAVSENTINEL_LIVE=1; firmas en CLAMAVSENTINEL_DB o en la carpeta de la app.
/// </summary>
public class LiveScanTests(ITestOutputHelper output)
{
    [Fact]
    public async Task Eicar_SeDetecta_ConClamdYConClamscan()
    {
        if (Environment.GetEnvironmentVariable("CLAMAVSENTINEL_LIVE") != "1")
        {
            output.WriteLine("CLAMAVSENTINEL_LIVE no es 1: prueba real omitida.");
            return;
        }

        var installation = Locate();
        var db = Environment.GetEnvironmentVariable("CLAMAVSENTINEL_DB") ?? AppPaths.ForCurrentUser().DatabaseDir;
        if (installation is null || !Directory.Exists(db)
            || !Directory.EnumerateFiles(db).Any(f => f.EndsWith(".cvd", StringComparison.Ordinal) || f.EndsWith(".cld", StringComparison.Ordinal)))
        {
            output.WriteLine("Sin ClamAV o sin firmas: prueba real omitida.");
            return;
        }

        using var temp = new TempDir();
        var files = Path.Combine(temp.Path, "files");
        Directory.CreateDirectory(files);
        var eicar = Path.Combine(files, "eicar.com");
        // Se arma en tiempo de ejecución para que el fuente no contenga la cadena completa.
        var parts = new[] { @"X5O!P%@AP[4\PZX54(P^)7CC)7}$", "EICAR-STANDARD-ANTIVIRUS", "-TEST-FILE!$H+H*" };
        try
        {
            File.WriteAllText(eicar, string.Concat(parts));
            await Task.Delay(500);
            if (!File.Exists(eicar) || File.ReadAllText(eicar).Length == 0)
            {
                throw new IOException("eliminado");
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            output.WriteLine("Otro antivirus (Defender) bloqueó el archivo EICAR: prueba omitida. " + ex.Message);
            return;
        }
        File.WriteAllText(Path.Combine(files, "limpio.txt"), "hola");

        var runner = new ProcessRunner();
        var history = new History.HistoryStore(Path.Combine(temp.Path, "history"));
        var baseEnv = new ScanEnvironment(AppSettings.Default, history, Path.Combine(temp.Path, "logs"), Path.Combine(temp.Path, "tmp"))
        {
            Installation = installation,
            ProcessRunner = runner,
            DatabaseDirectory = db,
        };

        if (installation.ClamdPath is not null)
        {
            await using var manager = new ClamdManager(
                new ClamdManagerOptions(installation.ClamdPath, Path.Combine(temp.Path, "clamd"), db, 400L << 20, 1024L << 20),
                runner,
                new NeverTrust());
            var clamd = await new ScanSession(ScanRequest.Custom([files]), baseEnv with { Scanners = new ClamdFileScannerProvider(manager) })
                .StartAsync().WaitAsync(TimeSpan.FromMinutes(5));
            output.WriteLine($"clamd: motor={clamd.Engine} estado={clamd.State} motivo={clamd.FallbackReason}");
            Assert.Contains(clamd.Detections, d => d.Path == eicar);
            Assert.Equal(1, clamd.ThreatsFound);
        }

        var fallback = await new ScanSession(ScanRequest.Custom([files]), baseEnv)
            .StartAsync().WaitAsync(TimeSpan.FromMinutes(5));
        output.WriteLine($"clamscan: estado={fallback.State} errores={fallback.Errors}");
        Assert.Equal(ScanEngineKind.Clamscan, fallback.Engine);
        Assert.Contains(fallback.Detections, d => d.Path == eicar);
    }

    private static ClamAvInstallation? Locate()
    {
        IEnumerable<string> known = OperatingSystem.IsWindows()
            ? [Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles), "ClamAV")]
            : OperatingSystem.IsMacOS()
                ? ["/opt/homebrew/bin", "/opt/homebrew/sbin", "/usr/local/bin", "/usr/local/sbin", "/opt/local/bin", "/opt/local/sbin"]
                : ["/usr/bin", "/usr/sbin", "/usr/local/bin", "/usr/local/sbin"];
        return new ClamAvLocator(known, Environment.GetEnvironmentVariable("PATH"), OperatingSystem.IsWindows() ? ".exe" : "").Locate();
    }

    private sealed class NeverTrust : IClamdOwnershipVerifier
    {
        public bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory) => false;
    }
}
