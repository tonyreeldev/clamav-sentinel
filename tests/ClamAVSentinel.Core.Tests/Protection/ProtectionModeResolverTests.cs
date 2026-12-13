using System.Globalization;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.Protection;

public class ProtectionModeResolverTests
{
    private static readonly AntivirusProduct DefenderOn = new("Microsoft Defender Antivirus", true, true, true, IsDefender: true);
    private static readonly AntivirusProduct DefenderOff = new("Microsoft Defender Antivirus", false, false, true, IsDefender: true);
    private static readonly AntivirusProduct ThirdPartyOn = new("ESET Security", true, true, true);

    private static ProtectionStatus With(params AntivirusProduct[] products) =>
        new() { Products = products, Source = "prueba" };

    public static TheoryData<ProtectionModeSetting, bool, bool, EffectiveProtectionMode, ProtectionModeReason> Matrix => new()
    {
        // ajuste, con antivirus activo, macOS → modo, motivo
        { ProtectionModeSetting.Auto, true, false, EffectiveProtectionMode.Complement, ProtectionModeReason.ActiveAntivirus },
        { ProtectionModeSetting.Auto, false, false, EffectiveProtectionMode.Suite, ProtectionModeReason.NoActiveAntivirus },
        { ProtectionModeSetting.Auto, true, true, EffectiveProtectionMode.Suite, ProtectionModeReason.MacOS },
        { ProtectionModeSetting.Auto, false, true, EffectiveProtectionMode.Suite, ProtectionModeReason.MacOS },
        { ProtectionModeSetting.Complement, true, false, EffectiveProtectionMode.Complement, ProtectionModeReason.ForcedComplement },
        { ProtectionModeSetting.Complement, false, false, EffectiveProtectionMode.Complement, ProtectionModeReason.ForcedComplement },
        { ProtectionModeSetting.Complement, false, true, EffectiveProtectionMode.Complement, ProtectionModeReason.ForcedComplement },
        { ProtectionModeSetting.Suite, true, false, EffectiveProtectionMode.Suite, ProtectionModeReason.ForcedSuite },
        { ProtectionModeSetting.Suite, false, false, EffectiveProtectionMode.Suite, ProtectionModeReason.ForcedSuite },
        { ProtectionModeSetting.Suite, true, true, EffectiveProtectionMode.Suite, ProtectionModeReason.ForcedSuite },
    };

    [Theory]
    [MemberData(nameof(Matrix))]
    public void Resolve_AjusteXAntivirusXMacOS(
        ProtectionModeSetting setting, bool antivirus, bool isMacOS, EffectiveProtectionMode mode, ProtectionModeReason reason)
    {
        var status = antivirus ? With(DefenderOn) : With(DefenderOff);

        var decision = ProtectionModeResolver.Resolve(setting, status, isMacOS);

        Assert.Equal(mode, decision.Mode);
        Assert.Equal(reason, decision.Reason);
    }

    [Fact]
    public void Auto_SinNingunProducto_EsSuite()
    {
        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, With(), isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Suite, decision.Mode);
        Assert.Equal(ProtectionModeReason.NoActiveAntivirus, decision.Reason);
        Assert.True(decision.OffersSuiteDefaults);
    }

    [Fact]
    public void Auto_EncendidoSinTiempoReal_NoCuentaComoActivo()
    {
        var noRealTime = DefenderOn with { RealTimeEnabled = false };

        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, With(noRealTime), isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Suite, decision.Mode);
    }

    [Fact]
    public void Auto_VariosActivos_NombraPrimeroAlDeTerceros()
    {
        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, With(DefenderOn, ThirdPartyOn), isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Complement, decision.Mode);
        Assert.Equal("ESET Security", decision.ProductName);
    }

    [Fact]
    public void Auto_Desconocido_SinRespuesta_EsSuitePorPrecaucion()
    {
        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, ProtectionStatus.Unknown("x", "falló"), isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Suite, decision.Mode);
        Assert.Equal(ProtectionModeReason.DetectionFailed, decision.Reason);
        // Suite por precaución, pero sin cambiar los ajustes del usuario (cuarentena, análisis diario).
        Assert.False(decision.OffersSuiteDefaults);
    }

    [Fact]
    public void Auto_Desconocido_ConDefenderActivo_EsComplemento()
    {
        // Windows Server: sin SecurityCenter2 pero Defender responde por su WMI.
        var status = new ProtectionStatus { Products = [DefenderOn], IsUnknown = true, DefenderResponded = true, Source = "MSFT_MpComputerStatus" };

        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, status, isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Complement, decision.Mode);
        Assert.Equal(ProtectionModeReason.ActiveAntivirus, decision.Reason);
    }

    [Fact]
    public void Auto_Desconocido_ConDefenderApagado_EsSuite()
    {
        var status = new ProtectionStatus { Products = [DefenderOff], IsUnknown = true, DefenderResponded = true };

        var decision = ProtectionModeResolver.Resolve(ProtectionModeSetting.Auto, status, isMacOS: false);

        Assert.Equal(EffectiveProtectionMode.Suite, decision.Mode);
        Assert.Equal(ProtectionModeReason.NoActiveAntivirus, decision.Reason);
    }

    [Fact]
    public void Describe_TodosLosMotivosTienenTextoEnLosDosIdiomas()
    {
        foreach (var reason in Enum.GetValues<ProtectionModeReason>())
        {
            foreach (var culture in new[] { "es", "en" })
            {
                var text = Strings.Get("ProtectionReason" + reason, CultureInfo.GetCultureInfo(culture));
                Assert.False(text.StartsWith('['), $"{reason} ({culture})");
            }
        }
    }

    [Fact]
    public void Describe_ActiveAntivirus_IncluyeElNombre()
    {
        var decision = new ProtectionModeDecision(EffectiveProtectionMode.Complement, ProtectionModeReason.ActiveAntivirus, "ESET Security");

        Assert.Contains("ESET Security", decision.Describe());
    }
}
