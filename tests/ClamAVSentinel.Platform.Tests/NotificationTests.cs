using System.Xml.Linq;
using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests;

public class ToastXmlTests
{
    [Fact]
    public void TituloYTexto_VanEnDosTextosDeToastGeneric()
    {
        var xml = ToastXml.Build(new AppNotification("Escaneo terminado", "Sin amenazas", NotificationSeverity.Warning));
        var doc = XDocument.Parse(xml);

        Assert.Equal("toast", doc.Root!.Name.LocalName);
        var binding = doc.Root.Element("visual")!.Element("binding")!;
        Assert.Equal("ToastGeneric", binding.Attribute("template")!.Value);
        Assert.Equal(["Escaneo terminado", "Sin amenazas"], binding.Elements("text").Select(e => e.Value));
        Assert.Null(doc.Root.Attribute("launch"));
        Assert.Null(doc.Root.Element("audio"));
        Assert.DoesNotContain("<?xml", xml);
    }

    [Fact]
    public void CaracteresEspeciales_SeEscapanYNoRompenElXml()
    {
        const string title = "<script>alert(\"x\")</script> & 'co'";
        const string body = "C:\\a&b\\<virus>.exe \"comillas\" 'simples' ]]> ñ 🛡";
        const string action = "page=quarantine&id=\"1\"<2>";
        var xml = ToastXml.Build(new AppNotification(title, body, NotificationSeverity.Threat, action));

        // Nada del texto del usuario aparece sin escapar.
        Assert.DoesNotContain("<script>", xml);
        Assert.DoesNotContain("<virus>", xml);
        Assert.Contains("&lt;script&gt;", xml);
        Assert.Contains("&amp;", xml);

        // Y al leerlo vuelve exacto: escapado, no recortado.
        var doc = XDocument.Parse(xml);
        var texts = doc.Root!.Element("visual")!.Element("binding")!.Elements("text").Select(e => e.Value).ToList();
        Assert.Equal([title, body], texts);
        Assert.Equal(action, doc.Root.Attribute("launch")!.Value);
        Assert.Single(doc.Root.Elements("visual"));
    }

    [Fact]
    public void ArgumentoDeAccion_VaEnLaunch()
    {
        var xml = ToastXml.Build(new AppNotification("Amenaza", "eicar.com", NotificationSeverity.Threat, "page=quarantine"));
        Assert.Equal("page=quarantine", XDocument.Parse(xml).Root!.Attribute("launch")!.Value);
    }

    [Fact]
    public void Informativa_SinSonido()
    {
        var xml = ToastXml.Build(new AppNotification("Firmas", "Al día", NotificationSeverity.Info));
        Assert.Equal("true", XDocument.Parse(xml).Root!.Element("audio")!.Attribute("silent")!.Value);
    }

    [Fact]
    public void CaracteresNoValidosEnXml_SeQuitan()
    {
        // Un nombre de archivo con controles no debe dejar sin notificación.
        var xml = ToastXml.Build(new AppNotification("A\u0001B", "x\u0000y\uD800z", NotificationSeverity.Warning));
        var texts = XDocument.Parse(xml).Root!.Element("visual")!.Element("binding")!.Elements("text").Select(e => e.Value);
        Assert.Equal(["AB", "xyz"], texts);
    }
}

public class StartMenuShortcutTests
{
    private const string Aumid = "TonyReel.ClamAVSentinel";

    [Fact]
    public void NeedsUpdate_SiFaltaOApuntaAOtroLadoOOtroAumid()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        const string exe = @"C:\Apps\ClamAVSentinel.exe";
        Assert.True(StartMenuShortcut.NeedsUpdate(null, exe, Aumid));
        Assert.True(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(null, Aumid), exe, Aumid));
        Assert.True(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(@"C:\Viejo\ClamAVSentinel.exe", Aumid), exe, Aumid));
        Assert.True(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(exe, null), exe, Aumid));
        Assert.True(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(exe, "Otro.Aumid"), exe, Aumid));
        Assert.False(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(exe, Aumid), exe, Aumid));
        // Mayúsculas distintas en la ruta: mismo archivo en Windows.
        Assert.False(StartMenuShortcut.NeedsUpdate(new ShortcutInfo(@"c:\apps\clamavsentinel.EXE", Aumid), exe, Aumid));
    }

    [Fact]
    public void Ensure_CreaLeeYCorrigeElAccesoDirecto()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        // En una carpeta temporal: no toca el menú Inicio real ni muestra nada.
        var dir = Path.Combine(Path.GetTempPath(), "cavs-lnk-" + Guid.NewGuid().ToString("N"));
        var lnk = Path.Combine(dir, "ClamAV Sentinel.lnk");
        var exe = Path.Combine(Environment.SystemDirectory, "notepad.exe");
        var otherExe = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        try
        {
            Assert.True(StartMenuShortcut.Ensure(lnk, exe, Aumid));
            var info = StartMenuShortcut.TryRead(lnk);
            Assert.NotNull(info);
            Assert.Equal(exe, info.TargetPath, ignoreCase: true);
            Assert.Equal(Aumid, info.AppUserModelId);

            // Ya está bien: no se reescribe.
            Assert.False(StartMenuShortcut.Ensure(lnk, exe, Aumid));

            // El exe se movió: se corrige.
            Assert.True(StartMenuShortcut.Ensure(lnk, otherExe, Aumid));
            Assert.Equal(otherExe, StartMenuShortcut.TryRead(lnk)!.TargetPath, ignoreCase: true);
        }
        finally
        {
            if (Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }
}

public class MacOsascriptNotifierTests
{
    [Fact]
    public void ScriptFijo_YDatosSoloEnArgv()
    {
        var runner = new FakeProcessRunner();
        var notifier = new MacOsascriptNotifier(runner);
        const string title = "Amenaza\" & do shell script \"rm -rf ~\" & \"";
        const string body = "end run\n' \\ $(whoami) `id`";

        Assert.True(notifier.Show(new AppNotification(title, body, NotificationSeverity.Threat, "page=quarantine")));

        var request = Assert.Single(runner.Started);
        Assert.Equal("/usr/bin/osascript", request.FileName);
        Assert.Equal(
            [
                "-e", "on run argv",
                "-e", "display notification (item 2 of argv) with title (item 1 of argv)",
                "-e", "end run",
                title,
                body,
            ],
            request.Arguments);
        // Ningún argumento de script (-e) contiene datos del usuario.
        var scriptLines = request.Arguments.Take(6).Where((_, i) => i % 2 == 1);
        Assert.All(scriptLines, line => Assert.DoesNotContain("Amenaza", line));
    }

    [Fact]
    public void TituloConGuionInicial_NoSeLeeComoOpcion()
    {
        var runner = new FakeProcessRunner();
        new MacOsascriptNotifier(runner).Show(new AppNotification("-s o", "-e", NotificationSeverity.Info));

        var args = Assert.Single(runner.Started).Arguments;
        Assert.Equal(" -s o", args[6]);
        Assert.Equal("-e", args[7]); // Tras el título getopt ya no lee opciones.
    }

    [Fact]
    public void SiOsascriptNoArranca_DevuelveFalse()
    {
        var runner = new FakeProcessRunner { StartFails = true };
        Assert.False(new MacOsascriptNotifier(runner).Show(new AppNotification("t", "b", NotificationSeverity.Info)));
    }

    [Fact]
    public void ActivatedNoSeDispara_YSePuedeSuscribir()
    {
        INotifier notifier = new MacOsascriptNotifier(new FakeProcessRunner());
        notifier.Activated += _ => Assert.Fail("osascript no informa del clic");
        notifier.Show(new AppNotification("t", "b", NotificationSeverity.Info, "page=quarantine"));
    }

    private sealed class FakeProcessRunner : IProcessRunner
    {
        public List<ProcessRequest> Started { get; } = [];

        public bool StartFails { get; init; }

        public Task<ProcessResult> RunAsync(ProcessRequest request, CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public IRunningProcess Start(ProcessRequest request)
        {
            if (StartFails)
            {
                throw new System.ComponentModel.Win32Exception(2, "No existe");
            }
            Started.Add(request);
            return new ExitedProcess();
        }
    }

    private sealed class ExitedProcess : IRunningProcess
    {
        public int Id => 1;
        public bool HasExited => true;
        public int? ExitCode => 0;
        public Task<int> WaitForExitAsync(CancellationToken cancellationToken = default) => Task.FromResult(0);
        public void Kill() { }
        public void Dispose() { }
    }
}

public class NotifierFactoryTests
{
    [Fact]
    public void CreateNotifier_SegunElSo()
    {
        var notifier = PlatformDefaults.CreateNotifier();
        if (OperatingSystem.IsMacOS())
        {
            Assert.IsType<MacOsascriptNotifier>(notifier);
        }
        else if (OperatingSystem.IsWindows())
        {
#if WINDOWS
            Assert.IsType<WindowsToastNotifier>(notifier);
#else
            Assert.IsType<NullNotifier>(notifier);
#endif
        }
        else
        {
            Assert.IsType<NullNotifier>(notifier);
        }
    }

#if WINDOWS
    /// <summary>
    /// Muestra un toast real; solo con <c>CLAMAVSENTINEL_LIVE=1</c>. Usa un AUMID y un acceso directo aparte
    /// ("ClamAV Sentinel (pruebas).lnk", apunta al host de pruebas) para no pisar el de la app.
    /// </summary>
    [Fact]
    public void Windows_ToastReal_SoloConVariableDeEntorno()
    {
        if (Environment.GetEnvironmentVariable("CLAMAVSENTINEL_LIVE") != "1" || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 10240))
        {
            return;
        }
        // AUMID nuevo en cada corrida: así se prueba la PRIMERA notificación de un AUMID, que es cuando Windows
        // responde ERROR_NOT_FOUND al consultar Setting (el fallo que impedía todas las notificaciones de la app).
        var aumid = "TonyReel.ClamAVSentinel.Tests." + Guid.NewGuid().ToString("N")[..8];
        var lnk = StartMenuShortcut.DefaultPath("ClamAV Sentinel (pruebas)");
        try
        {
            var notifier = new WindowsToastNotifier(aumid, lnk, Environment.ProcessPath);
            Assert.True(notifier.Show(new AppNotification(
                "ClamAV Sentinel <prueba> & \"comillas\"",
                "Toast de prueba: C:\\a&b\\<virus>.exe",
                NotificationSeverity.Threat,
                "page=quarantine")));
        }
        finally
        {
            File.Delete(lnk);
            Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(@"Software\Classes\AppUserModelId\" + aumid, throwOnMissingSubKey: false);
        }
    }
#endif
}
