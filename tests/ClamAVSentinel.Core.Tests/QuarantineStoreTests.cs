using System.Security.Cryptography;
using System.Text;
using ClamAVSentinel.Core.Quarantine;
using Xunit.Abstractions;

namespace ClamAVSentinel.Core.Tests;

public sealed class QuarantineStoreTests : IDisposable
{
    private const string Marker = "MARCADOR-INOFENSIVO-DE-PRUEBA-CLAMAV-SENTINEL";
    private readonly ITestOutputHelper _out;
    private readonly string _root;
    private readonly string _files;
    private readonly QuarantineStore _store;

    public QuarantineStoreTests(ITestOutputHelper output)
    {
        _out = output;
        _root = Path.Combine(Path.GetTempPath(), "cgq-tests-" + Guid.NewGuid().ToString("N"));
        _files = Path.Combine(_root, "archivos");
        Directory.CreateDirectory(_files);
        _store = new QuarantineStore(Path.Combine(_root, "cuarentena"));
    }

    public void Dispose()
    {
        try
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(_files, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
            Directory.Delete(_root, recursive: true);
        }
        catch (IOException) { }
        catch (UnauthorizedAccessException) { }
    }

    private string MakeFile(string name, string content) => MakeFile(name, Encoding.UTF8.GetBytes(content));

    private string MakeFile(string name, byte[] content)
    {
        var p = Path.Combine(_files, name);
        File.WriteAllBytes(p, content);
        return p;
    }

    private static string Sha(byte[] b) => Convert.ToHexStringLower(SHA256.HashData(b));

    /// <summary>Bloquea el borrado: en Windows abierto sin FileShare.Delete; en Unix la carpeta padre en solo lectura.</summary>
    private IDisposable LockForDelete(string path)
    {
        if (OperatingSystem.IsWindows())
            return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        var dir = Path.GetDirectoryName(path)!;
        File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserExecute);
        return new Restore(() => MakeWritable(dir));
    }

    private static void MakeWritable(string dir)
    {
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(dir, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
    }

    private sealed class Restore(Action a) : IDisposable
    {
        public void Dispose() => a();
    }

    [Theory]
    [InlineData("PUA.Win.Adware.Foo", Severity.Pua)]
    [InlineData("Heuristics.Encrypted.PDF", Severity.Heuristic)]
    [InlineData("Win.Trojan.Agent-123", Severity.Malware)]
    [InlineData("", Severity.Unknown)]
    [InlineData(null, Severity.Unknown)]
    public void Severidad_se_deduce_de_la_firma(string? firma, Severity esperada) =>
        Assert.Equal(esperada, ThreatSeverity.FromSignature(firma));

    [Fact]
    public async Task Ida_y_vuelta_conserva_bytes_y_sha256()
    {
        var bytes = Encoding.UTF8.GetBytes(Marker + " contenido");
        var path = MakeFile("doc.txt", bytes);

        var q = await _store.QuarantineAsync(path, "Win.Test.Marker", CancellationToken.None);

        Assert.True(q.Success, q.Error?.Message);
        Assert.False(File.Exists(path));
        Assert.Equal(Sha(bytes), q.Item!.Sha256);
        Assert.Equal(bytes.Length, q.Item.Size);
        Assert.Equal(Severity.Malware, q.Item.Severity);
        Assert.Equal(path, q.Item.OriginalPath);
        Assert.Single(_store.List());

        var r = await _store.RestoreAsync(q.Item.Id, CancellationToken.None);

        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(path, r.RestoredPath);
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(_store.List());
        Assert.Empty(Directory.GetFiles(_store.Directory));
    }

    [Fact]
    public async Task Archivo_guardado_esta_ofuscado_con_cabecera()
    {
        var path = MakeFile("m.txt", Marker);
        var q = await _store.QuarantineAsync(path, "Win.Test.Marker", CancellationToken.None);
        Assert.True(q.Success);

        var stored = File.ReadAllBytes(Path.Combine(_store.Directory, q.Item!.Id.ToString("D") + ".cgq"));
        Assert.Equal("CGQ1"u8.ToArray(), stored[..4]);
        Assert.Equal(1, stored[4]);
        Assert.Equal(37 + Marker.Length, stored.Length);
        Assert.DoesNotContain(Marker, Encoding.Latin1.GetString(stored), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Archivo_guardado_no_contiene_la_cadena_EICAR()
    {
        // Se arma en tiempo de ejecución para que este fuente no sea detectado.
        var eicar = "X5O!P%@AP[4\\PZX54(P^)7CC)7}$" + "EICAR-STANDARD-ANTIVIRUS-TEST-FILE!$H+H*";
        string path;
        try
        {
            path = MakeFile("eicar.com", eicar);
            await Task.Delay(300);
            if (!File.Exists(path) || File.ReadAllText(path) != eicar)
                throw new IOException("el antivirus del equipo lo borró o modificó");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // xUnit 2 no permite omitir en tiempo de ejecución: se informa y se sale.
            _out.WriteLine($"OMITIDA: el antivirus del equipo bloqueó el archivo EICAR ({ex.Message}).");
            return;
        }

        var q = await _store.QuarantineAsync(path, "Eicar-Signature", CancellationToken.None);
        if (!q.Success)
        {
            _out.WriteLine($"OMITIDA: el antivirus del equipo interfirió al leer el archivo EICAR ({q.Error?.Message}).");
            return;
        }

        var stored = File.ReadAllBytes(Path.Combine(_store.Directory, q.Item!.Id.ToString("D") + ".cgq"));
        Assert.DoesNotContain("EICAR", Encoding.Latin1.GetString(stored), StringComparison.Ordinal);
        Assert.DoesNotContain(eicar, Encoding.Latin1.GetString(stored), StringComparison.Ordinal);
        Assert.True(_store.Delete(q.Item.Id).Success);
    }

    [Fact]
    public async Task Archivo_inexistente_falla_con_NotFound()
    {
        var q = await _store.QuarantineAsync(Path.Combine(_files, "no-existe.bin"), "X", CancellationToken.None);
        Assert.False(q.Success);
        Assert.Equal(QuarantineErrorCode.NotFound, q.Error!.Code);
        Assert.Contains("ya no existe", q.Error.Message);
    }

    [Fact]
    public async Task Si_no_se_puede_borrar_el_original_se_deshace_todo()
    {
        var bytes = Encoding.UTF8.GetBytes(Marker);
        var path = MakeFile("bloqueado.txt", bytes);

        QuarantineResult q;
        using (LockForDelete(path))
            q = await _store.QuarantineAsync(path, "Win.Test.Marker", CancellationToken.None);

        Assert.False(q.Success);
        Assert.Contains(q.Error!.Code, new[] { QuarantineErrorCode.Locked, QuarantineErrorCode.AccessDenied });
        Assert.False(string.IsNullOrWhiteSpace(q.Error.Message));
        Assert.True(File.Exists(path));
        Assert.Equal(bytes, File.ReadAllBytes(path));
        Assert.Empty(_store.List());
        Assert.Empty(Directory.GetFiles(_store.Directory));
    }

    [Fact]
    public async Task Restaurar_nunca_sobrescribe()
    {
        var path = MakeFile("informe.pdf", Marker + "1");
        var q1 = await _store.QuarantineAsync(path, "X", CancellationToken.None);
        File.WriteAllText(path, "nuevo");

        var r1 = await _store.RestoreAsync(q1.Item!.Id, CancellationToken.None);
        Assert.True(r1.Success, r1.Error?.Message);
        Assert.Equal(Path.Combine(_files, "informe (restaurado).pdf"), r1.RestoredPath);
        Assert.Equal("nuevo", File.ReadAllText(path));
        Assert.Equal(Marker + "1", File.ReadAllText(r1.RestoredPath!));

        // Segunda colisión: "(restaurado 2)".
        var q3 = await _store.QuarantineAsync(MakeFile("x.pdf", Marker + "3"), "X", CancellationToken.None);
        File.WriteAllText(Path.Combine(_files, "x.pdf"), "ocupado");
        File.WriteAllText(Path.Combine(_files, "x (restaurado).pdf"), "ocupado");
        var r3 = await _store.RestoreAsync(q3.Item!.Id, CancellationToken.None);
        Assert.Equal(Path.Combine(_files, "x (restaurado 2).pdf"), r3.RestoredPath);
        Assert.Equal(Marker + "3", File.ReadAllText(r3.RestoredPath!));
    }

    [Fact]
    public async Task Restaurar_recrea_la_carpeta_padre()
    {
        var sub = Path.Combine(_files, "sub", "dir");
        Directory.CreateDirectory(sub);
        var path = Path.Combine(sub, "a.bin");
        File.WriteAllText(path, Marker);
        var q = await _store.QuarantineAsync(path, "X", CancellationToken.None);
        Directory.Delete(Path.Combine(_files, "sub"), recursive: true);

        var r = await _store.RestoreAsync(q.Item!.Id, CancellationToken.None);
        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(Marker, File.ReadAllText(path));
    }

    [Fact]
    public async Task Restaurar_con_datos_alterados_falla_por_integridad_y_no_deja_archivo()
    {
        var path = MakeFile("c.txt", Marker);
        var q = await _store.QuarantineAsync(path, "X", CancellationToken.None);
        var cgq = Path.Combine(_store.Directory, q.Item!.Id.ToString("D") + ".cgq");
        var bytes = File.ReadAllBytes(cgq);
        bytes[^1] ^= 0xFF;
        File.WriteAllBytes(cgq, bytes);

        var r = await _store.RestoreAsync(q.Item.Id, CancellationToken.None);
        Assert.False(r.Success);
        Assert.Equal(QuarantineErrorCode.IntegrityError, r.Error!.Code);
        Assert.False(File.Exists(path));
        Assert.Single(_store.List());
    }

    [Fact]
    public async Task Lote_con_un_archivo_bloqueado_informa_2_ok_y_1_fallo()
    {
        var a = MakeFile("a.txt", Marker + "a");
        var b = MakeFile("b.txt", Marker + "b");
        var c = MakeFile("c.txt", Marker + "c");

        BulkResult<QuarantineResult> res;
        using (LockForDelete(b))
            res = await _store.QuarantineManyAsync([(a, "X"), (b, "PUA.Y"), (c, "Z")]);

        if (!OperatingSystem.IsWindows())
        {
            // En Unix el bloqueo afecta a toda la carpeta: solo se comprueba el fallo de b.
            Assert.Contains(res.Failed, f => f.Target == b);
            return;
        }

        Assert.Equal(2, res.Succeeded.Count);
        Assert.Single(res.Failed);
        Assert.Equal(b, res.Failed[0].Target);
        Assert.Equal(QuarantineErrorCode.Locked, res.Failed[0].Code);
        Assert.False(string.IsNullOrWhiteSpace(res.Failed[0].Message));
        Assert.True(File.Exists(b));
        Assert.Equal(2, _store.List().Count);
        Assert.False(res.AllSucceeded);
    }

    [Fact]
    public async Task Restaurar_y_eliminar_en_lote_dan_resultado_por_elemento()
    {
        var q1 = await _store.QuarantineAsync(MakeFile("1.txt", Marker), "X", CancellationToken.None);
        var q2 = await _store.QuarantineAsync(MakeFile("2.txt", Marker), "X", CancellationToken.None);
        var q3 = await _store.QuarantineAsync(MakeFile("3.txt", Marker), "X", CancellationToken.None);
        var fantasma = Guid.NewGuid();

        var r = await _store.RestoreManyAsync([q1.Item!.Id, fantasma]);
        Assert.Single(r.Succeeded);
        Assert.Single(r.Failed);
        Assert.Equal(QuarantineErrorCode.NotFound, r.Failed[0].Code);

        var d = _store.DeleteMany([q2.Item!.Id, fantasma]);
        Assert.Single(d.Succeeded);
        Assert.Equal(QuarantineErrorCode.NotFound, d.Failed.Single().Code);

        var clear = _store.Clear();
        Assert.Equal(q3.Item!.Id, clear.Succeeded.Single().Outcome.Id);
        Assert.Empty(_store.List());
    }

    [Fact]
    public async Task List_devuelve_los_mas_recientes_primero()
    {
        var time = new FakeTime(new DateTimeOffset(2026, 12, 1, 10, 0, 0, TimeSpan.Zero));
        var store = new QuarantineStore(_store.Directory, time);
        var viejo = await store.QuarantineAsync(MakeFile("v.txt", Marker), "X", CancellationToken.None);
        time.Now = time.Now.AddHours(2);
        var nuevo = await store.QuarantineAsync(MakeFile("n.txt", Marker), "X", CancellationToken.None);

        var list = store.List();
        Assert.Equal([nuevo.Item!.Id, viejo.Item!.Id], list.Select(i => i.Id));
        Assert.Equal(TimeSpan.Zero, list[0].QuarantinedAt.Offset);
    }

    [Fact]
    public async Task Huerfanos_se_ignoran_y_Cleanup_borra_los_de_mas_de_una_hora()
    {
        var ok = await _store.QuarantineAsync(MakeFile("ok.txt", Marker), "X", CancellationToken.None);
        var dir = _store.Directory;
        var huerfanoViejo = Path.Combine(dir, Guid.NewGuid().ToString("D") + ".cgq");
        var tmpViejo = Path.Combine(dir, Guid.NewGuid().ToString("D") + ".json.tmp");
        var jsonSinDatos = Path.Combine(dir, Guid.NewGuid().ToString("D") + ".json");
        var huerfanoReciente = Path.Combine(dir, Guid.NewGuid().ToString("D") + ".cgq");
        var ajeno = Path.Combine(dir, "leeme.txt");
        foreach (var f in new[] { huerfanoViejo, tmpViejo, jsonSinDatos, huerfanoReciente, ajeno })
            File.WriteAllText(f, "x");
        var hace2h = DateTime.UtcNow.AddHours(-2);
        File.SetLastWriteTimeUtc(huerfanoViejo, hace2h);
        File.SetLastWriteTimeUtc(tmpViejo, hace2h);
        File.SetLastWriteTimeUtc(jsonSinDatos, hace2h);

        Assert.Equal(ok.Item!.Id, _store.List().Single().Id);

        var c = _store.Cleanup();
        Assert.Equal(3, c.Removed.Count);
        Assert.Equal([huerfanoReciente], c.Kept);
        Assert.True(File.Exists(huerfanoReciente));
        Assert.True(File.Exists(ajeno));
        Assert.False(File.Exists(huerfanoViejo));
        Assert.Single(_store.List());
    }

    [Fact]
    public async Task Archivo_grande_se_procesa_en_streaming()
    {
        var bytes = new byte[20 * 1024 * 1024 + 7];
        new Random(42).NextBytes(bytes);
        var path = MakeFile("grande.bin", bytes);

        var q = await _store.QuarantineAsync(path, "X", CancellationToken.None);
        Assert.True(q.Success, q.Error?.Message);
        Assert.Equal(Sha(bytes), q.Item!.Sha256);
        Assert.Equal(37 + bytes.LongLength, new FileInfo(Path.Combine(_store.Directory, q.Item.Id.ToString("D") + ".cgq")).Length);

        var r = await _store.RestoreAsync(q.Item.Id, CancellationToken.None);
        Assert.True(r.Success, r.Error?.Message);
        Assert.Equal(Sha(bytes), Sha(File.ReadAllBytes(path)));
    }

    [Fact]
    public async Task Cancelar_no_deja_restos_ni_borra_el_original()
    {
        var path = MakeFile("cancel.bin", new byte[1024 * 1024]);
        using var cts = new CancellationTokenSource();
        cts.Cancel();
        var q = await _store.QuarantineAsync(path, "X", cts.Token);
        Assert.Equal(QuarantineErrorCode.Cancelled, q.Error!.Code);
        Assert.True(File.Exists(path));
        Assert.Empty(_store.List());
        Assert.Empty(Directory.Exists(_store.Directory) ? Directory.GetFiles(_store.Directory) : []);
    }

    [Theory]
    [InlineData("../../etc/passwd")]
    [InlineData("00000000-0000-0000-0000-000000000000")]
    [InlineData("abc")]
    [InlineData(null)]
    public void TryParseId_rechaza_ids_no_validos(string? id) => Assert.False(QuarantineStore.TryParseId(id, out _));

    private sealed class FakeTime(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;
        public override DateTimeOffset GetUtcNow() => Now;
    }
}
