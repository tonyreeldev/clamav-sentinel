using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Platform.MacOS;
using ClamAVSentinel.Platform.Windows;

namespace ClamAVSentinel.Platform.Tests;

public class ProtectionProbeTests
{
    [Theory]
    [InlineData(397568u, true, true)]   // 0x061100 Defender activo, al día
    [InlineData(393472u, false, true)]  // 0x060100 Defender apagado
    [InlineData(397584u, true, false)]  // 0x061110 Defender activo, firmas desactualizadas
    [InlineData(266240u, true, true)]   // 0x041000 antivirus de terceros activo, al día
    [InlineData(262144u, false, true)]  // 0x040000 terceros apagado
    [InlineData(266256u, true, false)]  // 0x041010 terceros activo, desactualizado
    [InlineData(0x041100u, true, true)] // pospuesto ("snoozed") cuenta como activo
    public void DecodeProductState_ValoresReales(uint state, bool enabled, bool upToDate)
    {
        var decoded = WindowsProtectionState.DecodeProductState(state);

        Assert.Equal(enabled, decoded.Enabled);
        Assert.Equal(upToDate, decoded.UpToDate);
    }

    [Fact]
    public void DecodeProductState_FirmasConValorRaro_SonDesconocidas()
    {
        Assert.Null(WindowsProtectionState.DecodeProductState(0x061105).UpToDate);
    }

    [Fact]
    public void Combine_DefenderDeWmiMandaSobreElCentroDeSeguridad()
    {
        var status = WindowsProtectionState.Combine(
            [new SecurityCenterProduct("Windows Defender", 397568)],
            null,
            new DefenderComputerStatus(true, false, 0, false, "Normal"),
            null);

        var defender = Assert.Single(status.Products);
        Assert.Equal("Windows Defender", defender.Name);
        Assert.True(defender.IsDefender);
        Assert.True(defender.Enabled);
        Assert.False(defender.RealTimeEnabled);
        Assert.False(status.IsProtected);
        Assert.False(status.IsUnknown);
        Assert.True(status.DefenderResponded);
    }

    [Fact]
    public void Combine_BitdefenderAntesQueDefender_NoSeConfunde()
    {
        // SecurityCenter2 lista Bitdefender primero; su nombre contiene "defender" pero no es Microsoft Defender.
        var status = WindowsProtectionState.Combine(
            [new SecurityCenterProduct("Bitdefender Antivirus", 266240), new SecurityCenterProduct("Windows Defender", 393472)],
            null,
            new DefenderComputerStatus(true, true, 1, null, "Passive Mode"),
            null);

        Assert.True(status.IsProtected);
        var bitdefender = status.Products.Single(p => p.Name == "Bitdefender Antivirus");
        Assert.False(bitdefender.IsDefender);
        Assert.True(bitdefender.IsProtecting);
        Assert.True(status.Products.Single(p => p.Name == "Windows Defender").IsDefender);
    }

    [Theory]
    [InlineData("Windows Defender", true)]
    [InlineData("Microsoft Defender Antivirus", true)]
    [InlineData("Bitdefender Antivirus", false)]
    [InlineData("Bitdefender Total Security", false)]
    public void NombreDeDefender(string name, bool expected) =>
        Assert.Equal(expected, WindowsProtectionState.IsDefenderName(name));

    [Fact]
    public void Combine_TercerosActivo_DefenderPasivo()
    {
        var status = WindowsProtectionState.Combine(
            [new SecurityCenterProduct("Windows Defender", 393472), new SecurityCenterProduct("ESET Security", 266240)],
            null,
            new DefenderComputerStatus(true, true, 1, null, "Passive Mode"),
            null);

        Assert.True(status.IsProtected);
        Assert.False(status.Products.Single(p => p.IsDefender).IsProtecting);
        Assert.True(status.Products.Single(p => !p.IsDefender).IsProtecting);
    }

    [Fact]
    public void Combine_WindowsServer_SinCentroDeSeguridad_UsaDefender()
    {
        var status = WindowsProtectionState.Combine(null, "SecurityCenter2: no disponible", new DefenderComputerStatus(true, true, 10, null, "Normal"), null);

        var defender = Assert.Single(status.Products);
        Assert.Equal(WindowsProtectionState.DefaultDefenderName, defender.Name);
        Assert.True(defender.IsProtecting);
        Assert.False(defender.UpToDate); // 10 días > 7
        Assert.True(status.IsUnknown);
        Assert.True(status.IsConclusive);
        Assert.Equal(WindowsProtectionState.DefenderSource, status.Source);
    }

    [Fact]
    public void Combine_NadaResponde_EsDesconocido()
    {
        var status = WindowsProtectionState.Combine(null, "a", null, "b");

        Assert.True(status.IsUnknown);
        Assert.False(status.IsConclusive);
        Assert.Empty(status.Products);
        Assert.Equal("a | b", status.Error);
    }

    [Fact]
    public void Combine_DefenderApagadoNoListado_NoSeAgrega()
    {
        var status = WindowsProtectionState.Combine(
            [new SecurityCenterProduct("ESET Security", 266240)],
            null,
            new DefenderComputerStatus(false, false, null, null, "Normal"),
            null);

        Assert.Equal("ESET Security", Assert.Single(status.Products).Name);
    }

    [Fact]
    public async Task MacProbe_SinAntivirusCompleto()
    {
        var status = await new MacProtectionProbe().ProbeAsync();

        Assert.Empty(status.Products);
        Assert.False(status.IsUnknown);
        Assert.Contains("XProtect", status.Source);
    }

    [Fact]
    public async Task Windows_SondaReal_NoLanza()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // Solo Windows.
        }
        IProtectionProbe probe = PlatformDefaults.CreateProtectionProbe();
        Assert.IsType<WindowsProtectionProbe>(probe);

        var status = await probe.ProbeAsync();

        Assert.NotNull(status);
        Assert.False(string.IsNullOrEmpty(status.Source));
    }
}
