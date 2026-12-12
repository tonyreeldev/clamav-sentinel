using System.Text;
using ClamAVSentinel.Core.Engine.Signatures;

namespace ClamAVSentinel.Core.Tests.Engine;

public class SignatureInfoTests
{
    private static byte[] Header(string text) =>
        Encoding.ASCII.GetBytes(text.PadRight(SignatureInfo.HeaderSize, ' '));

    private static void WriteDb(string dir, string file, string header, int extraBytes = 1000)
    {
        var bytes = Header(header).Concat(new byte[extraBytes]).ToArray();
        File.WriteAllBytes(Path.Combine(dir, file), bytes);
    }

    [Theory]
    [InlineData("05 Dec 2026 07-29 -0500")] // formato de sigtool
    [InlineData("05 Dec 2026 07:29 -0500")]
    public void ParseHeader_CabeceraReal(string date)
    {
        var db = SignatureInfo.ParseHeader("daily", "daily.cvd",
            Header("ClamAV-VDB:" + date + ":27482:2074596:90:a1b2c3d4e5f60718293a4b5c6d7e8f90:sigXYZ:raynman:1796473740"),
            123456);

        Assert.NotNull(db);
        Assert.Equal(27482, db.Version);
        Assert.Equal(2074596, db.SignatureCount);
        Assert.Equal(90, db.FunctionalityLevel);
        Assert.Equal(123456, db.FileSize);
        Assert.Equal(new DateTimeOffset(2026, 12, 5, 7, 29, 0, TimeSpan.FromHours(-5)), db.BuildDate);
    }

    [Fact]
    public void ParseHeader_FechaIlegible_UsaStime()
    {
        var db = SignatureInfo.ParseHeader("main", "main.cvd",
            Header("ClamAV-VDB:fecha rara:62:6647427:90:abc:sig:sigmgr:1632760440"), 10);

        Assert.NotNull(db);
        Assert.Equal(62, db.Version);
        Assert.Equal(DateTimeOffset.FromUnixTimeSeconds(1632760440), db.BuildDate);
    }

    [Theory]
    [InlineData("04 Mar 2024 09:10 +0000")]
    [InlineData("04 Mar 2024 09-10 +0000")]
    [InlineData("4 Mar 2024 09:10 +0000")]
    [InlineData("04 Mar 2024  09:10   +0000")]
    public void ParseBuildTime_Tolerante(string value) =>
        Assert.Equal(new DateTimeOffset(2024, 3, 4, 9, 10, 0, TimeSpan.Zero), SignatureInfo.ParseBuildTime(value));

    [Theory]
    [InlineData("")]
    [InlineData("NoEsClamAV:1:2:3:4")]
    [InlineData("ClamAV-VDB:fecha:noesnumero:3:4")]
    public void ParseHeader_Invalida_DevuelveNull(string text) =>
        Assert.Null(SignatureInfo.ParseHeader("x", "x", Header(text), 0));

    [Fact]
    public void Read_PrefiereLaVersionMasNuevaYCalculaHasSignatures()
    {
        using var tmp = new TempDir();
        WriteDb(tmp.Path, "main.cvd", "ClamAV-VDB:16 Sep 2021 14-32 -0400:62:6647427:90:x:y:sigmgr:1631817120");
        WriteDb(tmp.Path, "daily.cvd", "ClamAV-VDB:01 Dec 2026 07:29 -0500:27470:2070000:90:x:y:raynman:1796128140");
        WriteDb(tmp.Path, "daily.cld", "ClamAV-VDB:05 Dec 2026 07:29 -0500:27482:2074596:90:x:y:raynman:1796473740", 5000);

        var info = SignatureInfo.Read(tmp.Path);

        Assert.True(info.HasSignatures);
        Assert.Equal(2, info.Databases.Count);
        var daily = info.Get("daily")!;
        Assert.Equal(27482, daily.Version);
        Assert.EndsWith("daily.cld", daily.FilePath);
        Assert.Equal(SignatureInfo.HeaderSize + 5000, daily.FileSize);
        Assert.Null(info.Get("bytecode"));
    }

    [Fact]
    public void Read_CarpetaVacia_SinFirmas()
    {
        using var tmp = new TempDir();
        var info = SignatureInfo.Read(tmp.Path);
        Assert.False(info.HasSignatures);
        Assert.Empty(info.Databases);
    }

    [Fact]
    public void Read_SoloBytecode_NoCuentaComoFirmas()
    {
        using var tmp = new TempDir();
        WriteDb(tmp.Path, "bytecode.cvd", "ClamAV-VDB:01 Dec 2026 07:29 -0500:335:86:90:x:y:raynman:1796128140");
        Assert.False(SignatureInfo.Read(tmp.Path).HasSignatures);
    }
}
