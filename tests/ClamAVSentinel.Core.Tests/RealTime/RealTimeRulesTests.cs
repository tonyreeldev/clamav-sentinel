using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests.RealTime;

public class RealTimeRulesTests
{
    [Theory]
    [InlineData("setup.exe", RealTimeLevel.Safe, true)]
    [InlineData("factura.pdf", RealTimeLevel.Safe, false)]
    [InlineData("factura.pdf", RealTimeLevel.Balanced, true)]
    [InlineData("notas.txt", RealTimeLevel.Balanced, false)]
    [InlineData("notas.txt", RealTimeLevel.Strict, true)]
    [InlineData("foto.jpg", RealTimeLevel.Strict, false)]
    [InlineData("foto.jpg", RealTimeLevel.Expert, true)]
    [InlineData("SETUP.EXE", RealTimeLevel.Safe, true)]
    [InlineData("sin_extension", RealTimeLevel.Balanced, false)]
    public void ShouldScan_PorNivel(string name, RealTimeLevel level, bool expected) =>
        Assert.Equal(expected, RealTimeRules.ShouldScan(Path.Combine("carpeta", name), level));

    [Theory]
    [InlineData("setup.exe.crdownload")]
    [InlineData("setup.exe.part")]
    [InlineData("setup.exe.download")]
    [InlineData("archivo.tmp")]
    [InlineData("~$Libro.xlsm")]
    public void TemporalesDeDescarga_NuncaSeAnalizan(string name)
    {
        var path = Path.Combine("carpeta", name);
        Assert.True(RealTimeRules.IsDownloadTemp(path));
        Assert.False(RealTimeRules.ShouldScan(path, RealTimeLevel.Expert));
    }

    [Fact]
    public void ContenidoDeUnPaqueteDownloadDeSafari_SeIgnora() =>
        Assert.True(RealTimeRules.IsDownloadTemp(Path.Combine("Downloads", "app.dmg.download", "app.dmg")));

    [Fact]
    public void CuarentenaYReanalisisPorNivel()
    {
        Assert.False(RealTimeRules.For(RealTimeLevel.Safe).AutoQuarantine);
        Assert.True(RealTimeRules.For(RealTimeLevel.Balanced).AutoQuarantine);
        Assert.False(RealTimeRules.For(RealTimeLevel.Balanced).RescanOnModify);
        Assert.True(RealTimeRules.For(RealTimeLevel.Strict).RescanOnModify);
        Assert.True(RealTimeRules.For(RealTimeLevel.Expert).AllExtensions);
    }
}
