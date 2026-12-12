using ClamAVSentinel.App;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.App.Tests;

public class TrayStatusTests
{
    private static TrayInputs AllGood => new(
        AntivirusLost: false,
        RealTimeEnabled: true,
        RealTimeState: RealTimeState.Active,
        RealTimePaused: false,
        Engine: EngineState.Running,
        HasSignatures: true);

    [Fact]
    public void TodoEnOrden_Azul() => Assert.Equal(TrayLevel.Ok, TrayStatus.Compute(AllGood));

    [Fact]
    public void MotorEnEspera_SigueAzul() =>
        Assert.Equal(TrayLevel.Ok, TrayStatus.Compute(AllGood with { Engine = EngineState.Stopped }));

    [Theory]
    [MemberData(nameof(Rojos))]
    public void Problemas_Rojo(TrayInputs inputs) => Assert.Equal(TrayLevel.Error, TrayStatus.Compute(inputs));

    public static TheoryData<TrayInputs> Rojos => new()
    {
        AllGood with { AntivirusLost = true },
        AllGood with { RealTimeState = RealTimeState.Error },
        AllGood with { Engine = EngineState.Error },
    };

    [Theory]
    [MemberData(nameof(Ambar))]
    public void ApagadoOPendiente_Ambar(TrayInputs inputs) => Assert.Equal(TrayLevel.Warning, TrayStatus.Compute(inputs));

    public static TheoryData<TrayInputs> Ambar => new()
    {
        AllGood with { RealTimeEnabled = false, RealTimeState = RealTimeState.Off },
        AllGood with { RealTimePaused = true },
        AllGood with { RealTimeState = RealTimeState.Starting },
        AllGood with { HasSignatures = false },
        AllGood with { Engine = EngineState.Missing },
    };

    [Fact]
    public void TiempoRealApagadoConError_NoEsRojo() =>
        Assert.Equal(TrayLevel.Warning, TrayStatus.Compute(AllGood with { RealTimeEnabled = false, RealTimeState = RealTimeState.Error }));

    [Fact]
    public void CadaNivelTieneIconoYTexto()
    {
        foreach (var level in Enum.GetValues<TrayLevel>())
        {
            Assert.StartsWith("avares://ClamAVSentinel/Assets/tray-", TrayStatus.IconAsset(level));
            Assert.False(Core.Localization.Strings.Get(TrayStatus.TooltipKey(level)).StartsWith('['));
        }
    }
}

public class LaunchOptionsTests
{
    [Fact]
    public void SinArgumentos() => Assert.Equal(new LaunchOptions(false, null), LaunchOptions.Parse([]));

    [Fact]
    public void Background() => Assert.True(LaunchOptions.Parse(["--background"]).Background);

    [Fact]
    public void Salir() => Assert.True(LaunchOptions.Parse(["--EXIT"]).Exit);

    [Fact]
    public void Programado()
    {
        var id = Guid.NewGuid();
        Assert.Equal(id, LaunchOptions.Parse(["--scheduled", id.ToString("D")]).ScheduledId);
    }

    [Theory]
    [InlineData("--scheduled")]
    [InlineData("--scheduled", "no-es-guid")]
    public void ProgramadoMalFormado_SeIgnora(params string[] args) => Assert.Null(LaunchOptions.Parse(args).ScheduledId);

    [Theory]
    [InlineData(@"C:\src\ClamAV\src\ClamAVSentinel.App\bin\Debug\net10.0-windows10.0.19041.0\ClamAVSentinel.exe", true)]
    [InlineData("/Users/x/app/bin/Release/net10.0/ClamAVSentinel", true)]
    [InlineData(@"C:\Program Files\ClamAV Sentinel\ClamAVSentinel.exe", false)]
    public void CompilacionDeDesarrollo_NoSeRegistraAlIniciar(string exe, bool dev) =>
        Assert.Equal(dev, ProtectionService.IsDevelopmentBuild(exe));
}

public class ScheduledScansTests
{
    [Theory]
    [InlineData(ScanType.Quick, ScheduledAction.Quarantine, true)]
    [InlineData(ScanType.Full, ScheduledAction.ReportOnly, false)]
    public void Pedido_ConSuTipoYSuAccion(ScanType type, ScheduledAction action, bool quarantine)
    {
        var request = ScheduledScans.BuildRequest(new ScheduledScanSettings { Type = type, Action = action })!;
        Assert.Equal(type, request.Type);
        Assert.True(request.Scheduled);
        Assert.Equal(quarantine, request.AutoQuarantine);
    }

    [Fact]
    public void PersonalizadoSinRutas_NoSirve() =>
        Assert.Null(ScheduledScans.BuildRequest(new ScheduledScanSettings { Type = ScanType.Custom }));

    [Fact]
    public void Buscar_DistingueInexistenteDeApagado()
    {
        var off = new ScheduledScanSettings { Enabled = false };
        var settings = AppSettings.Default with { Schedules = [off] };

        Assert.Null(ScheduledScans.Find(settings, Guid.NewGuid(), out var e1, out var notFound1));
        Assert.True(notFound1);
        Assert.NotNull(e1);

        Assert.Null(ScheduledScans.Find(settings, off.Id, out var e2, out var notFound2));
        Assert.False(notFound2);
        Assert.NotNull(e2);
    }

    private static ScanResult Result(ScanState state, int scanned, int threats = 0, string? failure = null) => new()
    {
        Id = Guid.NewGuid(),
        Request = ScanRequest.Quick(scheduled: true),
        State = state,
        FilesScanned = scanned,
        FailureMessage = failure,
        Detections = Enumerable.Range(0, threats).Select(i => new ScanDetection($"/x/{i}", "Firma", Core.Quarantine.Severity.Malware)).ToList(),
    };

    [Fact]
    public void Notificacion_Limpio()
    {
        var n = ScheduledScans.ResultNotification(Result(ScanState.Completed, 120), new NotificationSettings())!;
        Assert.Equal(NotificationSeverity.Info, n.Severity);
        Assert.Contains("120", n.Body);
    }

    [Fact]
    public void Notificacion_ConAmenazas_AunqueSoloAmenazas()
    {
        var n = ScheduledScans.ResultNotification(Result(ScanState.Completed, 10, threats: 2), new NotificationSettings { ThreatsOnly = true })!;
        Assert.Equal(NotificationSeverity.Threat, n.Severity);
        Assert.Contains("2", n.Title);
        Assert.Equal("page=quarantine", n.ActionArgument);
    }

    [Fact]
    public void Notificacion_Fallo()
    {
        var n = ScheduledScans.ResultNotification(Result(ScanState.Failed, 0, failure: "sin motor"), new NotificationSettings())!;
        Assert.Equal("sin motor", n.Body);
    }

    [Fact]
    public void Notificacion_ApagadasOLimpioConSoloAmenazas_NoSale()
    {
        Assert.Null(ScheduledScans.ResultNotification(Result(ScanState.Completed, 5, threats: 1), new NotificationSettings { Enabled = false }));
        Assert.Null(ScheduledScans.ResultNotification(Result(ScanState.Completed, 5), new NotificationSettings { ThreatsOnly = true }));
        Assert.Null(ScheduledScans.ResultNotification(Result(ScanState.Cancelled, 5), new NotificationSettings()));
    }
}

public class EngineVersionTests
{
    [Theory]
    [InlineData("ClamAV 1.5.5/28209/Sat Dec 12 01:27:00 2026", "1.5.5")]
    [InlineData("ClamAV 1.4.2", "1.4.2")]
    [InlineData(null, "")]
    [InlineData("  ", "")]
    public void VersionCorta(string? full, string expected) => Assert.Equal(expected, EngineService.ShortVersion(full));
}
