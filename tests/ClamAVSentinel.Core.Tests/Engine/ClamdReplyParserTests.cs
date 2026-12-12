using ClamAVSentinel.Core.Engine.Clamd;

namespace ClamAVSentinel.Core.Tests.Engine;

public class ClamdReplyParserTests
{
    [Theory]
    [InlineData("/home/u/doc.pdf: OK")]
    [InlineData("C:\\Users\\Tony Reel\\doc.pdf: OK\0")]
    [InlineData("/tmp/a: b/c.txt: OK")]
    public void Ok_EsLimpio(string reply) =>
        Assert.IsType<ScanReply.Clean>(ClamdReplyParser.Parse(reply));

    [Fact]
    public void Found_DevuelveLaFirma()
    {
        var r = ClamdReplyParser.Parse("/tmp/eicar.com: Win.Test.EICAR_HDB-1 FOUND");
        Assert.Equal("Win.Test.EICAR_HDB-1", Assert.IsType<ScanReply.Infected>(r).Signature);
    }

    [Fact]
    public void Found_ConDosPuntosEnLaRuta()
    {
        var r = ClamdReplyParser.Parse("C:\\datos: copia\\a: b.exe: Eicar-Signature FOUND");
        Assert.Equal("Eicar-Signature", Assert.IsType<ScanReply.Infected>(r).Signature);
    }

    [Theory]
    [InlineData("/iso/grande.iso: Heuristics.Limits.Exceeded.MaxFileSize FOUND", "Heuristics.Limits.Exceeded.MaxFileSize")]
    [InlineData("/iso/x.zip: Heuristics.Limits.Exceeded.MaxScanSize FOUND", "Heuristics.Limits.Exceeded.MaxScanSize")]
    [InlineData("/a: b/x.zip: Heuristics.Limits.Exceeded.MaxRecursion FOUND", "Heuristics.Limits.Exceeded.MaxRecursion")]
    public void LimitesExcedidos_NoEsLimpioNiInfeccion(string reply, string signature)
    {
        var r = ClamdReplyParser.Parse(reply);
        Assert.Equal(signature, Assert.IsType<ScanReply.LimitsExceeded>(r).Signature);
    }

    [Fact]
    public void Error_ConRutaConocida_DevuelveSoloElMensaje()
    {
        const string path = "/tmp/a: b.txt";
        var r = ClamdReplyParser.Parse(path + ": lstat() failed: No such file or directory. ERROR", path);
        Assert.Equal("lstat() failed: No such file or directory.", Assert.IsType<ScanReply.Error>(r).Message);
    }

    [Fact]
    public void Error_SinRuta_ConservaElTexto()
    {
        var r = ClamdReplyParser.Parse("/x: Access denied. ERROR");
        Assert.Contains("Access denied.", Assert.IsType<ScanReply.Error>(r).Message);
    }

    [Theory]
    [InlineData("")]
    [InlineData("\0")]
    [InlineData("   ")]
    public void Vacio_EsError(string reply) =>
        Assert.IsType<ScanReply.Error>(ClamdReplyParser.Parse(reply));

    [Fact]
    public void ComandoDesconocido_EsError() =>
        Assert.IsType<ScanReply.Error>(ClamdReplyParser.Parse("UNKNOWN COMMAND"));

    [Fact]
    public void VariasLineas_GanaLaInfeccion()
    {
        var r = ClamdReplyParser.Parse("/d/a: OK\n/d/b: Eicar FOUND\n/d/c: Heuristics.Limits.Exceeded.MaxFileSize FOUND");
        Assert.Equal("Eicar", Assert.IsType<ScanReply.Infected>(r).Signature);
    }
}
