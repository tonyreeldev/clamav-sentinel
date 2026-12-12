using ClamAVSentinel.Core.Scheduling;
using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests.Scheduling;

/// <summary>Comandos de schtasks y launchctl con un ejecutor falso: no se toca el programador real.</summary>
public sealed class SchedulerBackendTests : IDisposable
{
    private const string Schtasks = @"C:\Windows\System32\schtasks.exe";

    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cavs-sched-" + Guid.NewGuid().ToString("N"));

    public SchedulerBackendTests() => Directory.CreateDirectory(_dir);

    public void Dispose()
    {
        try
        {
            Directory.Delete(_dir, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    // ---- Windows ----

    [Fact]
    public async Task Windows_Crear_UsaXmlTemporalYLoBorra()
    {
        string? xmlFile = null;
        string? xmlContent = null;
        var runner = new FakeProcessRunner(r =>
        {
            xmlFile = r.Arguments[2];
            xmlContent = File.ReadAllText(xmlFile);
            return (0, [], []);
        });
        var backend = new WindowsSchedulerBackend(runner, Schtasks, _dir);

        await backend.CreateOrUpdateAsync(Samples.Daily, Samples.WindowsExe);

        var request = Assert.Single(runner.Requests);
        Assert.Equal(Schtasks, request.FileName);
        Assert.Equal(["/create", "/xml", xmlFile!, "/tn", WindowsTaskXml.TaskName(Samples.Id), "/f"], request.Arguments);
        Assert.Contains("--scheduled " + Samples.Id.ToString("D"), xmlContent);
        Assert.False(File.Exists(xmlFile), "el XML temporal debe borrarse");
    }

    [Fact]
    public async Task Windows_CodigoDistintoDeCero_LanzaConElDetalle()
    {
        var runner = new FakeProcessRunner(_ => (1, [], ["ERROR: Acceso denegado."]));
        var backend = new WindowsSchedulerBackend(runner, Schtasks, _dir);

        var ex = await Assert.ThrowsAsync<SchedulerException>(() => backend.DeleteAsync(Samples.Id));
        Assert.Contains("Acceso denegado", ex.Message);
        Assert.Empty(Directory.GetFiles(_dir));
    }

    [Fact]
    public async Task Windows_Lista_SoloLasPropiasDirectas()
    {
        var own = Guid.NewGuid();
        string[] csv =
        [
            $"\"\\ClamAV Sentinel\\{own:D}\",\"12/31/2026 11:45:00 PM\",\"Listo\"",
            $"\"\\ClamAV Sentinel\\{own:D}\",\"N/A\",\"Listo\"",
            "\"\\ClamAV Sentinel\\no-es-guid\",\"N/A\",\"Listo\"",
            $"\"\\ClamAV Sentinel\\sub\\{Guid.NewGuid():D}\",\"N/A\",\"Listo\"",
            $"\"\\Otra\\{Guid.NewGuid():D}\",\"N/A\",\"Listo\"",
            "",
            "INFO: No hay tareas",
        ];
        var backend = new WindowsSchedulerBackend(new FakeProcessRunner(_ => (0, csv, [])), Schtasks, _dir);

        Assert.Equal([own], await backend.ListAsync());
    }

    // ---- macOS ----

    [Fact]
    public async Task Mac_Crear_DescargaEscribeYCarga()
    {
        var runner = new FakeProcessRunner(r => r.Arguments[0] == "bootout" ? (3, [], ["No such process"]) : (0, [], []));
        var backend = new MacSchedulerBackend(runner, _dir, () => 501);

        await backend.CreateOrUpdateAsync(Samples.Daily, Samples.MacExe);

        var plist = Path.Combine(_dir, LaunchAgentPlist.FileName(Samples.Id));
        Assert.True(File.Exists(plist));
        Assert.Equal(Samples.Expected("agent-daily.plist"), Samples.Normalize(File.ReadAllText(plist)));
        Assert.Equal(2, runner.Requests.Count);
        Assert.Equal(["bootout", "gui/501/" + LaunchAgentPlist.Label(Samples.Id)], runner.Requests[0].Arguments);
        Assert.Equal(["bootstrap", "gui/501", plist], runner.Requests[1].Arguments);
        Assert.All(runner.Requests, r => Assert.Equal(MacSchedulerBackend.LaunchctlPath, r.FileName));
    }

    [Fact]
    public async Task Mac_ListaYBorra_SoloLasPropias()
    {
        var runner = new FakeProcessRunner(_ => (113, [], ["Could not find specified service"]));
        var backend = new MacSchedulerBackend(runner, _dir, () => 501);
        var own = Path.Combine(_dir, LaunchAgentPlist.FileName(Samples.Id));
        File.WriteAllText(own, "x");
        File.WriteAllText(Path.Combine(_dir, "com.otra.app.plist"), "x");
        File.WriteAllText(Path.Combine(_dir, LaunchAgentPlist.LabelPrefix + "no-es-guid.plist"), "x");

        Assert.Equal([Samples.Id], await backend.ListAsync());

        // No estaba cargado (113): no es error, y el archivo se borra igual.
        await backend.DeleteAsync(Samples.Id);
        Assert.False(File.Exists(own));
        Assert.True(File.Exists(Path.Combine(_dir, "com.otra.app.plist")));
    }

    [Fact]
    public async Task Mac_BorrarConOtroError_Lanza()
    {
        var backend = new MacSchedulerBackend(new FakeProcessRunner(_ => (5, [], ["Input/output error"])), _dir, () => 501);
        await Assert.ThrowsAsync<SchedulerException>(() => backend.DeleteAsync(Samples.Id));
    }

    [Fact]
    public async Task Mac_SinCarpetaDeAgentes_ListaVacia()
    {
        var backend = new MacSchedulerBackend(new FakeProcessRunner(), Path.Combine(_dir, "no-existe"), () => 501);
        Assert.Empty(await backend.ListAsync());
    }

    [Fact]
    public async Task SinSoporte_NoListaYNoRegistra()
    {
        var backend = new UnsupportedSchedulerBackend();
        Assert.Empty(await backend.ListAsync());
        await Assert.ThrowsAsync<PlatformNotSupportedException>(() => backend.CreateOrUpdateAsync(Samples.Daily, "/x"));
    }
}
