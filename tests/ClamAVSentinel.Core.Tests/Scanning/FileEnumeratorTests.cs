using System.Diagnostics;
using ClamAVSentinel.Core.Exclusions;
using ClamAVSentinel.Core.Scanning;
using Xunit.Abstractions;

namespace ClamAVSentinel.Core.Tests.Scanning;

public class FileEnumeratorTests(ITestOutputHelper output) : IDisposable
{
    private readonly TempDir _temp = new();

    public void Dispose() => _temp.Dispose();

    private string Make(string relative)
    {
        var path = Path.Combine(_temp.Path, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "x");
        return path;
    }

    private static List<string> Names(IEnumerable<ScanFileEntry> entries, string root) =>
        entries.Select(e => Path.GetRelativePath(root, e.Path).Replace('\\', '/')).Order(StringComparer.Ordinal).ToList();

    [Fact]
    public void RecorreTodo_SaltandoCarpetasYArchivosExcluidos()
    {
        Make("a.txt");
        Make("b.vhdx");
        Make("sub/c.txt");
        Make("sub/node_modules/d.js");
        Make("skip/e.txt");
        var matcher = new ExclusionMatcher(["*.vhdx", "node_modules", Path.Combine(_temp.Path, "skip")]);

        var names = Names(new FileEnumerator(matcher).Enumerate([_temp.Path]), _temp.Path);

        Assert.Equal(["a.txt", "sub/c.txt"], names);
    }

    [Fact]
    public void CarpetaExcluida_NoSeAbre()
    {
        Make("keep/a.txt");
        Make("skip/deep/b.txt");
        var skip = Path.Combine(_temp.Path, "skip");
        // Sin permiso de lectura: si el recorrido la abriera, se informaría un error.
        var denied = DenyListing(skip);
        try
        {
            var errors = new List<string>();
            var matcher = new ExclusionMatcher([skip]);

            var names = Names(new FileEnumerator(matcher).Enumerate([_temp.Path], (p, _) => errors.Add(p)), _temp.Path);

            Assert.Equal(["keep/a.txt"], names);
            Assert.Empty(errors);
        }
        finally
        {
            if (denied)
            {
                RestoreListing(skip);
            }
        }
    }

    [Fact]
    public void CarpetasExactasOmitidas_NoSeAbrenPeroLasRaicesSi()
    {
        Make("vol/a.txt");
        Make("vol/x/b.txt");
        Make("root.txt");
        var vol = Path.Combine(_temp.Path, "vol");
        var enumerator = new FileEnumerator(skipDirectories: [vol]);

        var fromParent = Names(enumerator.Enumerate([_temp.Path]), _temp.Path);
        var fromSkippedRoot = Names(enumerator.Enumerate([vol]), _temp.Path);

        Assert.Equal(["root.txt"], fromParent);
        Assert.Equal(["vol/a.txt", "vol/x/b.txt"], fromSkippedRoot);
    }

    [Fact]
    public void NoRecursivo_SoloPrimerNivel()
    {
        Make("a.txt");
        Make("sub/b.txt");

        var names = Names(new FileEnumerator(recursive: false).Enumerate([_temp.Path]), _temp.Path);

        Assert.Equal(["a.txt"], names);
    }

    [Fact]
    public void ArchivoComoRaiz_SeDevuelveConSuTamano()
    {
        var file = Make("solo.txt");

        var entry = Assert.Single(new FileEnumerator().Enumerate([file]));

        Assert.Equal(file, entry.Path);
        Assert.Equal(1, entry.Length);
    }

    [Fact]
    public void NoSigueUnionesNiEnlaces()
    {
        Make("real/a.txt");
        var outside = Path.Combine(_temp.Path, "outside");
        Directory.CreateDirectory(outside);
        File.WriteAllText(Path.Combine(outside, "fuera.txt"), "x");
        var root = Path.Combine(_temp.Path, "real");
        var link = Path.Combine(root, "enlace");

        if (!TryCreateDirectoryLink(link, outside))
        {
            output.WriteLine("No se pudo crear la unión/enlace en este equipo: prueba omitida.");
            return;
        }
        // Enlace a archivo (en Windows puede requerir modo desarrollador; si falla se prueba solo la carpeta).
        var fileLink = Path.Combine(root, "enlace.txt");
        try
        {
            File.CreateSymbolicLink(fileLink, Path.Combine(outside, "fuera.txt"));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            fileLink = null;
            output.WriteLine("Sin permiso para enlaces simbólicos de archivo: " + ex.Message);
        }

        var names = Names(new FileEnumerator().Enumerate([root]), root);

        Assert.Equal(["a.txt"], names);
        Directory.Delete(link);
        if (fileLink is not null)
        {
            File.Delete(fileLink);
        }
    }

    [Fact]
    public void RaizInexistente_SeInforma()
    {
        var errors = new List<(string, string)>();
        var missing = Path.Combine(_temp.Path, "nada");

        var list = new FileEnumerator().Enumerate([missing], (p, m) => errors.Add((p, m))).ToList();

        Assert.Empty(list);
        Assert.Equal(missing, Assert.Single(errors).Item1);
    }

    [Fact]
    public void CarpetaSinPermiso_SeInformaYSeSigue()
    {
        Make("ok/a.txt");
        Make("denied/b.txt");
        var denied = Path.Combine(_temp.Path, "denied");
        if (!DenyListing(denied))
        {
            output.WriteLine("No se pudo quitar el permiso de lectura: prueba omitida.");
            return;
        }
        try
        {
            if (CanList(denied))
            {
                output.WriteLine("El usuario sigue pudiendo leer la carpeta (¿administrador/root?): prueba omitida.");
                return;
            }
            var errors = new List<string>();

            var names = Names(new FileEnumerator().Enumerate([_temp.Path], (p, _) => errors.Add(p)), _temp.Path);

            Assert.Equal(["ok/a.txt"], names);
            Assert.Equal([denied], errors);
        }
        finally
        {
            RestoreListing(denied);
        }
    }

    private static bool CanList(string dir)
    {
        try
        {
            Directory.EnumerateFileSystemEntries(dir).ToList();
            return true;
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            return false;
        }
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        if (OperatingSystem.IsWindows())
        {
            // Las uniones (mklink /J) no requieren privilegios, a diferencia de los enlaces simbólicos.
            var ok = Run(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", "mklink", "/J", link, target]);
            return ok && Directory.Exists(link);
        }
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return false;
        }
    }

    private static bool DenyListing(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            return Run(Path.Combine(Environment.SystemDirectory, "icacls.exe"), [dir, "/deny", Environment.UserName + ":(RD)"]);
        }
        File.SetUnixFileMode(dir, UnixFileMode.None);
        return true;
    }

    private static void RestoreListing(string dir)
    {
        if (OperatingSystem.IsWindows())
        {
            Run(Path.Combine(Environment.SystemDirectory, "icacls.exe"), [dir, "/remove:d", Environment.UserName]);
        }
        else
        {
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        }
    }

    private static bool Run(string exe, IEnumerable<string> args)
    {
        var psi = new ProcessStartInfo(exe) { RedirectStandardOutput = true, RedirectStandardError = true, UseShellExecute = false };
        foreach (var a in args)
        {
            psi.ArgumentList.Add(a);
        }
        using var p = Process.Start(psi)!;
        p.StandardOutput.ReadToEnd();
        p.StandardError.ReadToEnd();
        p.WaitForExit();
        return p.ExitCode == 0;
    }

    [Fact]
    public void RaizLiviana_SoloArchivosDeRiesgoRecientes()
    {
        var root = Path.Combine(_temp.Path, "Temp");
        Make("Temp/nuevo.exe");
        Make("Temp/sub/script.ps1");
        Make("Temp/datos.tmp");
        var viejo = Make("Temp/viejo.dll");
        File.SetLastWriteTimeUtc(viejo, DateTime.UtcNow.AddDays(-60));
        File.SetCreationTimeUtc(viejo, DateTime.UtcNow.AddDays(-60));
        Make("Otra/datos.tmp");

        var enumerator = new FileEnumerator(lightRoots: [root]);
        var entries = enumerator.Enumerate([root, Path.Combine(_temp.Path, "Otra")]).ToList();

        Assert.Equal(["Otra/datos.tmp", "Temp/nuevo.exe", "Temp/sub/script.ps1"], Names(entries, _temp.Path));
    }

    [Fact]
    public void SubcarpetaSinPermiso_SeOmite_PeroRaizSinPermisoEsError()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var root = Path.Combine(_temp.Path, "raiz");
        Make("raiz/ok.txt");
        Make("raiz/bloqueada/x.txt");
        var blocked = new DirectoryInfo(Path.Combine(root, "bloqueada"));
        var me = System.Security.Principal.WindowsIdentity.GetCurrent().User!;
        var deny = new System.Security.AccessControl.FileSystemAccessRule(
            me, System.Security.AccessControl.FileSystemRights.ListDirectory, System.Security.AccessControl.AccessControlType.Deny);
        var acl = blocked.GetAccessControl();
        acl.AddAccessRule(deny);
        blocked.SetAccessControl(acl);
        try
        {
            var errors = new List<string>();
            var skips = new List<string>();
            var entries = new FileEnumerator().Enumerate([root], (p, _) => errors.Add(p), default, (p, _) => skips.Add(p)).ToList();
            Assert.Equal(["raiz/ok.txt"], Names(entries, _temp.Path));
            Assert.Empty(errors);
            Assert.Equal([blocked.FullName], skips);

            // La raíz elegida sin permiso sí es error, aunque haya onSkip.
            errors.Clear();
            skips.Clear();
            _ = new FileEnumerator().Enumerate([blocked.FullName], (p, _) => errors.Add(p), default, (p, _) => skips.Add(p)).ToList();
            Assert.Single(errors);
            Assert.Empty(skips);
        }
        finally
        {
            acl.RemoveAccessRule(deny);
            blocked.SetAccessControl(acl);
        }
    }
}
