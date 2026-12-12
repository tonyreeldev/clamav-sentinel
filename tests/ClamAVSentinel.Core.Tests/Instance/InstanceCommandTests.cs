using ClamAVSentinel.Core.Instance;

namespace ClamAVSentinel.Core.Tests.Instance;

public class InstanceCommandTests
{
    [Fact]
    public void ToJson_IsOneCamelCaseLine_WithKebabKinds()
    {
        var id = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

        Assert.Equal("""{"kind":"show"}""", InstanceCommand.Show().ToJson());
        Assert.Equal("""{"kind":"scan-scheduled","id":"0f8fad5b-d9cb-469f-a165-70867728950e"}""", InstanceCommand.ScanScheduled(id).ToJson());

        var json = InstanceCommand.ScanPaths([@"C:\Mis documentos\línea" + "\n" + "dos"]).ToJson();
        Assert.StartsWith("""{"kind":"scan-paths","paths":[""", json);
        Assert.DoesNotContain('\n', json);
    }

    [Fact]
    public void RoundTrip_AllKinds()
    {
        var commands = new[]
        {
            InstanceCommand.Show(),
            InstanceCommand.ScanScheduled(Guid.NewGuid()),
            InstanceCommand.ScanPaths(["/Users/tony/Descargas/año 2026", @"C:\Program Files\Árbol ñ"]),
        };

        foreach (var c in commands)
        {
            Assert.True(InstanceCommand.TryParse(c.ToJson(), out var back));
            Assert.Equal(c, back);
        }
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("no es json")]
    [InlineData("{")]
    [InlineData("[]")]
    [InlineData("null")]
    [InlineData("{}")]
    [InlineData("""{"kind":"format-disk"}""")]
    [InlineData("""{"kind":3}""")]
    [InlineData("""{"kind":"scan-scheduled"}""")]
    [InlineData("""{"kind":"scan-scheduled","id":"00000000-0000-0000-0000-000000000000"}""")]
    [InlineData("""{"kind":"scan-scheduled","id":"abc"}""")]
    [InlineData("""{"kind":"scan-paths"}""")]
    [InlineData("""{"kind":"scan-paths","paths":[]}""")]
    [InlineData("""{"kind":"scan-paths","paths":[null]}""")]
    [InlineData("""{"kind":"scan-paths","paths":[" "]}""")]
    [InlineData("""{"kind":"scan-paths","paths":"C:\\"}""")]
    public void TryParse_Malformed_ReturnsFalseWithoutThrowing(string? line)
    {
        Assert.False(InstanceCommand.TryParse(line, out var command));
        Assert.Null(command);
    }

    [Fact]
    public void TryParse_TooLong_ReturnsFalse()
    {
        var path = new string('a', InstanceCommand.MaxMessageBytes);
        var json = $$"""{"kind":"scan-paths","paths":["{{path}}"]}""";

        Assert.False(InstanceCommand.TryParse(json, out _));
    }

    [Fact]
    public void TryParse_IgnoresUnknownProperties()
    {
        Assert.True(InstanceCommand.TryParse("""{"kind":"show","extra":1}""", out var c));
        Assert.Equal(InstanceCommand.Show(), c);
    }

    [Fact]
    public void Factories_RejectInvalidArguments()
    {
        Assert.Throws<ArgumentException>(() => InstanceCommand.ScanScheduled(Guid.Empty));
        Assert.Throws<ArgumentException>(() => InstanceCommand.ScanPaths([]));
        Assert.Throws<ArgumentException>(() => InstanceCommand.ScanPaths(["ok", ""]));
    }

    [Fact]
    public void Salir_IdaYVuelta()
    {
        var json = InstanceCommand.Exit().ToJson();
        Assert.Equal("{\"kind\":\"exit\"}", json);
        Assert.True(InstanceCommand.TryParse(json, out var parsed));
        Assert.Equal(InstanceCommandKind.Exit, parsed!.Kind);
    }
}
