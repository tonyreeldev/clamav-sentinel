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

    /// <summary>
    /// Detección real sin EICAR (Defender lo borra): firma propia .ndb que marca un archivo inofensivo.
    /// Recorre clamd (arranque, protocolo, respuesta) y el plan B con clamscan.
    /// </summary>
    [Fact]
    public async Task FirmaPropia_SeDetecta_ConClamdYConClamscan()
    {
        if (Environment.GetEnvironmentVariable("CLAMAVSENTINEL_LIVE") != "1" || Locate() is not { } installation)
        {
            output.WriteLine("Prueba real omitida.");
            return;
        }
        using var temp = new TempDir();
        // Espacio en la ruta a propósito: clamd.conf tiene que aceptarlo.
        var db = Path.Combine(temp.Path, "base de firmas");
        var files = Path.Combine(temp.Path, "archivos con espacio");
        Directory.CreateDirectory(db);
        Directory.CreateDirectory(files);
        const string marker = "CLAMAV-SENTINEL-PRUEBA-INOFENSIVA-7f3a";
        var hex = Convert.ToHexString(System.Text.Encoding.ASCII.GetBytes(marker)).ToLowerInvariant();
        File.WriteAllText(Path.Combine(db, "sentinel-prueba.ndb"), $"Sentinel.Prueba.Inofensiva:0:*:{hex}\n");
        var target = Path.Combine(files, "marcado.txt");
        File.WriteAllText(target, "texto " + marker + " fin");
        File.WriteAllText(Path.Combine(files, "limpio.txt"), "hola");

        var runner = new ProcessRunner();
        var env = new ScanEnvironment(AppSettings.Default, new History.HistoryStore(Path.Combine(temp.Path, "history")),
            Path.Combine(temp.Path, "logs"), Path.Combine(temp.Path, "tmp"))
        {
            Installation = installation, ProcessRunner = runner, DatabaseDirectory = db,
        };
        if (installation.ClamdPath is not null)
        {
            await using var manager = new ClamdManager(
                new ClamdManagerOptions(installation.ClamdPath, Path.Combine(temp.Path, "clamd dir"), db, 400L << 20, 1024L << 20), runner, new NeverTrust());
            var r = await new ScanSession(ScanRequest.Custom([files]), env with { Scanners = new ClamdFileScannerProvider(manager) })
                .StartAsync().WaitAsync(TimeSpan.FromMinutes(3));
            output.WriteLine($"clamd: motor={r.Engine} estado={r.State} motivo={r.FallbackReason} detecciones={string.Join(", ", r.Detections.Select(d => d.Signature))}");
            Assert.Equal(ScanEngineKind.Clamd, r.Engine);
            Assert.Equal(target, Assert.Single(r.Detections).Path);
            Assert.Equal(2, r.FilesScanned);
        }
        var f = await new ScanSession(ScanRequest.Custom([files]), env).StartAsync().WaitAsync(TimeSpan.FromMinutes(3));
        output.WriteLine($"clamscan: motor={f.Engine} estado={f.State} errores={f.Errors} detecciones={string.Join(", ", f.Detections.Select(d => d.Signature))}");
        Assert.Equal(ScanEngineKind.Clamscan, f.Engine);
        Assert.Equal(target, Assert.Single(f.Detections).Path);
    }

    /// <summary>clamd con las firmas reales descargadas, en la ruta real del usuario (con espacio): arranca y da limpio.</summary>
    [Fact]
    public async Task FirmasReales_ArchivosLimpios_ClamdArrancaYDaLimpio()
    {
        var db = AppPaths.ForCurrentUser().DatabaseDir;
        if (Environment.GetEnvironmentVariable("CLAMAVSENTINEL_LIVE") != "1" || Locate() is not { ClamdPath: { } clamdPath } installation
            || !ClamAVSentinel.Core.Engine.Signatures.SignatureInfo.Read(db).HasSignatures)
        {
            output.WriteLine("Prueba real omitida.");
            return;
        }
        using var temp = new TempDir();
        var files = Path.Combine(temp.Path, "limpios");
        Directory.CreateDirectory(files);
        for (var i = 0; i < 20; i++)
            File.WriteAllText(Path.Combine(files, $"doc{i}.txt"), "contenido normal " + i);
        var runner = new ProcessRunner();
        var started = DateTime.UtcNow;
        await using var manager = new ClamdManager(
            new ClamdManagerOptions(clamdPath, Path.Combine(temp.Path, "clamd"), db, 400L << 20, 1024L << 20), runner, new NeverTrust());
        var env = new ScanEnvironment(AppSettings.Default, new History.HistoryStore(Path.Combine(temp.Path, "history")),
            Path.Combine(temp.Path, "logs"), Path.Combine(temp.Path, "tmp"))
        {
            Installation = installation, ProcessRunner = runner, DatabaseDirectory = db, Scanners = new ClamdFileScannerProvider(manager),
        };
        var r = await new ScanSession(ScanRequest.Custom([files]), env).StartAsync().WaitAsync(TimeSpan.FromMinutes(5));
        output.WriteLine($"motor={r.Engine} estado={r.State} archivos={r.FilesScanned} motivo={r.FallbackReason} tiempo total={(DateTime.UtcNow - started).TotalSeconds:0}s");
        Assert.Equal(ScanEngineKind.Clamd, r.Engine);
        Assert.True(r.IsClean);
        Assert.Equal(20, r.FilesScanned);
    }

    /// <summary>Descarga real de firmas a la carpeta de la app, igual que el botón «Descargar firmas».</summary>
    [Fact]
    public async Task Freshclam_DescargaFirmas_EnLaCarpetaDeLaApp()
    {
        if (Environment.GetEnvironmentVariable("CLAMAVSENTINEL_LIVE") != "1" || Locate() is not { FreshclamPath: { } freshclam })
        {
            output.WriteLine("Prueba real omitida.");
            return;
        }
        var paths = AppPaths.ForCurrentUser();
        paths.EnsureCreated();
        var updater = new ClamAVSentinel.Core.Engine.Signatures.FreshclamUpdater(new ProcessRunner(), freshclam, paths.DatabaseDir, Path.Combine(paths.ClamAvDir, "freshclam.conf"));
        updater.OutputLine += line => output.WriteLine(line);
        var result = await updater.UpdateAsync();
        output.WriteLine("Resultado: " + result);
        Assert.IsNotType<ClamAVSentinel.Core.Engine.Signatures.UpdateResult.Failed>(result);
        Assert.True(ClamAVSentinel.Core.Engine.Signatures.SignatureInfo.Read(paths.DatabaseDir).HasSignatures);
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
