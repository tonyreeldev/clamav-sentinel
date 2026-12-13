using ClamAVSentinel.Core.Scanning;

namespace ClamAVSentinel.Core.Tests.Scanning;

public class ScanTargetsTests : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Dir(string relative)
    {
        var p = Path.Combine(_temp.Path, relative);
        Directory.CreateDirectory(p);
        return p;
    }

    [Fact]
    public void Rapido_SoloExistentes_SinDuplicados_SoloLasMasExternas()
    {
        var home = Dir("home");
        var docs = Dir(Path.Combine("home", "Documents"));
        var downloads = Dir("Downloads");
        var downloads2 = Dir("Downloads2");
        var missing = Path.Combine(_temp.Path, "no-existe");
        var targets = new ScanTargets(() => [docs, home, downloads, downloads + Path.DirectorySeparatorChar, missing, downloads2, ""], () => []);

        var quick = targets.Quick();

        // "Downloads2" no está dentro de "Downloads" (límite de carpeta).
        Assert.Equal(new[] { home, downloads, downloads2 }.Order(StringComparer.Ordinal), quick.Order(StringComparer.Ordinal));
    }

    [Fact]
    public void Rapido_MismaListaEnLaAppYEnElProgramado()
    {
        var targets = ScanTargets.Default;

        var app = targets.Resolve(ScanRequest.Quick()).Roots;
        var scheduled = targets.Resolve(ScanRequest.Quick(scheduled: true)).Roots;

        Assert.Equal(app, scheduled);
        Assert.All(app, p => Assert.True(Directory.Exists(p), p));
        // Ninguna dentro de otra.
        Assert.Equal(app.Count, ScanTargets.KeepOutermost(app, StringComparison.OrdinalIgnoreCase).Count);
    }

    [Fact]
    public void Rapido_IncluyeLasCarpetasDelSistema()
    {
        var candidates = ScanTargets.DefaultQuickCandidates().ToList();

        Assert.Contains(candidates, p => p.EndsWith("Downloads", StringComparison.OrdinalIgnoreCase));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(Environment.GetFolderPath(Environment.SpecialFolder.Startup), candidates);
            Assert.Contains(candidates, p => p.EndsWith(Path.Combine("AppData", "Local", "Temp"), StringComparison.OrdinalIgnoreCase));
        }
        if (OperatingSystem.IsMacOS())
        {
            Assert.Contains("/Applications", candidates);
            Assert.Contains(candidates, p => p.EndsWith("Library/LaunchAgents", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Completo_RaicesYCarpetasOmitidasInyectadas()
    {
        var a = Dir("a");
        var b = Dir(Path.Combine("a", "b"));
        var targets = new ScanTargets(() => [], () => [a, b, a], () => [Path.Combine(a, "skip")]);

        var resolved = targets.Resolve(ScanRequest.Full());

        // En el completo conviven raíz y volumen montado debajo (p. ej. "/" y /Volumes/X).
        Assert.Equal([a, b], resolved.Roots);
        Assert.Equal([Path.Combine(a, "skip")], resolved.SkipDirectories);
    }

    [Fact]
    public void Completo_PorDefecto_UnidadesFijasExistentes()
    {
        var roots = ScanTargets.DefaultFullRoots().ToList();

        Assert.NotEmpty(roots);
        Assert.All(roots, r => Assert.True(Directory.Exists(r), r));
        if (OperatingSystem.IsWindows())
        {
            Assert.Contains(roots, r => string.Equals(r, Path.GetPathRoot(Environment.SystemDirectory), StringComparison.OrdinalIgnoreCase));
        }
        else
        {
            Assert.Contains("/", roots);
        }
    }

    [Fact]
    public void Personalizado_ArchivosYCarpetas()
    {
        var dir = Dir("x");
        var file = Path.Combine(dir, "f.txt");
        File.WriteAllText(file, "");
        var other = Path.Combine(_temp.Path, "y.txt");
        var targets = new ScanTargets(() => [], () => []);

        var resolved = targets.Resolve(ScanRequest.Custom([file, dir, other]));

        Assert.Equal([dir, other], resolved.Roots.Order(StringComparer.Ordinal).ToList());
        Assert.Empty(resolved.SkipDirectories);
    }

    [Fact]
    public void Rapido_MarcaTempComoLiviana()
    {
        var root = Path.GetTempPath();
        var temp = Path.Combine(root, "cs-light-" + Guid.NewGuid().ToString("N"));
        var docs = Path.Combine(root, "cs-docs-" + Guid.NewGuid().ToString("N"));
        var targets = new ScanTargets(() => [docs, temp], () => [], directoryExists: _ => true, quickLight: () => [temp]);

        var resolved = targets.Resolve(new ScanRequest { Type = ScanType.Quick });

        Assert.Equal(2, resolved.Roots.Count);
        Assert.Equal([ScanTargets.Normalize(temp)], resolved.LightRoots);
    }
}
