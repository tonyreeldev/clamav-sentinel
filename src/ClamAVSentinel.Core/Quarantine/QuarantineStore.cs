using System.Security.Cryptography;
using System.Text.Json;

namespace ClamAVSentinel.Core.Quarantine;

/// <summary>
/// Cuarentena ofuscada. Por elemento: <c>&lt;id&gt;.cgq</c> (cabecera "CGQ1" + versión + clave de 32 bytes, luego el
/// contenido XOR con la clave repetida) y <c>&lt;id&gt;.json</c> con los metadatos. Orden de escritura:
/// json.tmp → cgq → renombrar json, así un corte nunca deja elementos listables sin datos.
/// </summary>
public sealed class QuarantineStore
{
    private static readonly byte[] Magic = "CGQ1"u8.ToArray();
    private const byte FormatVersion = 1;
    private const int KeyLength = 32;
    private const int HeaderLength = 4 + 1 + KeyLength;
    private const int BufferSize = 128 * 1024;
    private const string DataExt = ".cgq";
    private const string MetaExt = ".json";
    private const string TmpExt = ".json.tmp";
    private static readonly TimeSpan OrphanMinAge = TimeSpan.FromHours(1);

    private readonly TimeProvider _time;

    public QuarantineStore(string quarantineDir, TimeProvider? timeProvider = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(quarantineDir);
        Directory = Path.GetFullPath(quarantineDir);
        _time = timeProvider ?? TimeProvider.System;
    }

    public string Directory { get; }

    /// <summary>Acepta solo ids GUID en formato "D" (evita inyección de rutas).</summary>
    public static bool TryParseId(string? text, out Guid id) =>
        Guid.TryParseExact(text, "D", out id) && id != Guid.Empty;

    // ---------- Poner en cuarentena ----------

    public async Task<QuarantineResult> QuarantineAsync(string filePath, string threatName, CancellationToken ct = default)
    {
        string source;
        try
        {
            source = Path.GetFullPath(filePath);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return Fail(filePath, QuarantineErrorCode.NotFound, $"Ruta no válida: {ex.Message}");
        }

        if (!File.Exists(source))
            return Fail(source, QuarantineErrorCode.NotFound, "El archivo ya no existe.");
        if (IsInsideStore(source))
            return Fail(source, QuarantineErrorCode.AccessDenied, "El archivo ya está dentro de la carpeta de cuarentena.");

        var id = Guid.NewGuid();
        var (data, meta, tmp) = PathsFor(id);
        var key = RandomNumberGenerator.GetBytes(KeyLength);

        try
        {
            System.IO.Directory.CreateDirectory(Directory);

            // 1) Metadatos provisionales (.json.tmp): marca la operación en curso.
            var provisional = new QuarantineItem(id, source, threatName ?? "", ThreatSeverity.FromSignature(threatName),
                "", 0, _time.GetUtcNow());
            await WriteMetaAsync(tmp, provisional, ct).ConfigureAwait(false);

            // 2) Datos ofuscados, calculando el SHA-256 de los bytes originales al vuelo.
            string sha;
            long size;
            await using (var input = new FileStream(source, FileMode.Open, FileAccess.Read,
                             FileShare.Read | FileShare.Delete, BufferSize, useAsync: true))
            await using (var output = new FileStream(data, FileMode.CreateNew, FileAccess.Write, FileShare.None,
                             BufferSize, useAsync: true))
            {
                await output.WriteAsync(Magic, ct).ConfigureAwait(false);
                output.WriteByte(FormatVersion);
                await output.WriteAsync(key, ct).ConfigureAwait(false);
                (sha, size) = await CopyXorAsync(input, output, key, plainIsInput: true, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            // 3) Metadatos definitivos y renombrado: desde aquí el elemento es listable.
            var item = provisional with { Sha256 = sha, Size = size };
            await WriteMetaAsync(tmp, item, ct).ConfigureAwait(false);
            File.Move(tmp, meta);

            // 4) Borrar el original; si no se puede, deshacer para no dejar dos copias.
            var deleteError = TryDeleteOriginal(source);
            if (deleteError is not null)
            {
                RemoveQuietly(meta, data, tmp);
                return new QuarantineResult(source, null, deleteError with
                {
                    Message = $"No se pudo quitar el original, no se puso en cuarentena: {deleteError.Message}",
                });
            }

            return new QuarantineResult(source, item, null);
        }
        catch (OperationCanceledException)
        {
            RemoveQuietly(meta, data, tmp);
            return Fail(source, QuarantineErrorCode.Cancelled, "Operación cancelada.");
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            RemoveQuietly(meta, data, tmp);
            var err = MapException(ex);
            return new QuarantineResult(source, null, err);
        }
    }

    public async Task<BulkResult<QuarantineResult>> QuarantineManyAsync(
        IEnumerable<(string path, string threat)> files, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(files);
        var ok = new List<BulkSuccess<QuarantineResult>>();
        var failed = new List<BulkFailure>();
        foreach (var (path, threat) in files)
        {
            var r = ct.IsCancellationRequested
                ? Fail(path, QuarantineErrorCode.Cancelled, "Operación cancelada.")
                : await QuarantineAsync(path, threat, ct).ConfigureAwait(false);
            if (r.Success)
                ok.Add(new BulkSuccess<QuarantineResult>(r.SourcePath, r));
            else
                failed.Add(new BulkFailure(r.SourcePath, null, r.Error!.Code, r.Error.Message));
        }
        return new BulkResult<QuarantineResult>(ok, failed);
    }

    // ---------- Listar ----------

    /// <summary>Elementos completos (json + cgq), los más recientes primero. Ignora huérfanos y temporales.</summary>
    public IReadOnlyList<QuarantineItem> List()
    {
        if (!System.IO.Directory.Exists(Directory))
            return [];
        var items = new List<QuarantineItem>();
        foreach (var meta in System.IO.Directory.EnumerateFiles(Directory, "*" + MetaExt))
        {
            if (!TryParseId(Path.GetFileNameWithoutExtension(meta), out var id))
                continue;
            var item = TryLoad(id);
            if (item is not null)
                items.Add(item);
        }
        return items.OrderByDescending(i => i.QuarantinedAt).ToList();
    }

    /// <summary>Busca un elemento por id; null si no existe o le faltan datos.</summary>
    public QuarantineItem? Get(Guid id) => id == Guid.Empty ? null : TryLoad(id);

    // ---------- Restaurar ----------

    public async Task<RestoreResult> RestoreAsync(Guid id, CancellationToken ct = default)
    {
        var item = Get(id);
        if (item is null)
            return new RestoreResult(id, null, null, Err(QuarantineErrorCode.NotFound, "El elemento ya no está en la cuarentena."));

        var (data, meta, _) = PathsFor(id);
        string? written = null;
        try
        {
            await using var input = new FileStream(data, FileMode.Open, FileAccess.Read, FileShare.Read, BufferSize, useAsync: true);
            var header = new byte[HeaderLength];
            await input.ReadExactlyAsync(header, ct).ConfigureAwait(false);
            if (!header.AsSpan(0, 4).SequenceEqual(Magic) || header[4] != FormatVersion)
                return new RestoreResult(id, item, null, Err(QuarantineErrorCode.IntegrityError, "El archivo de cuarentena está dañado (cabecera no válida)."));
            var key = header.AsSpan(5, KeyLength).ToArray();

            var parent = Path.GetDirectoryName(item.OriginalPath);
            if (!string.IsNullOrEmpty(parent))
                System.IO.Directory.CreateDirectory(parent);

            // CreateNew garantiza que nunca se sobrescribe, aun con carreras.
            FileStream output = OpenFreeDestination(item.OriginalPath, out written);
            string sha;
            long size;
            await using (output)
            {
                (sha, size) = await CopyXorAsync(input, output, key, plainIsInput: false, ct).ConfigureAwait(false);
                await output.FlushAsync(ct).ConfigureAwait(false);
                output.Flush(flushToDisk: true);
            }

            if (size != item.Size || !string.Equals(sha, item.Sha256, StringComparison.Ordinal))
            {
                TryDelete(written);
                return new RestoreResult(id, item, null, Err(QuarantineErrorCode.IntegrityError,
                    "El contenido restaurado no coincide con el SHA-256 guardado; no se restauró."));
            }

            // Verificado: recién ahora se quita de la cuarentena.
            string? warning = null;
            await input.DisposeAsync().ConfigureAwait(false);
            try
            {
                File.Delete(meta);
                TryDelete(data);
            }
            catch (Exception ex) when (IsIoException(ex))
            {
                warning = $"Se restauró, pero no se pudo quitar de la cuarentena: {MapException(ex).Message}";
            }
            return new RestoreResult(id, item, written, null, warning);
        }
        catch (OperationCanceledException)
        {
            if (written is not null) TryDelete(written);
            return new RestoreResult(id, item, null, Err(QuarantineErrorCode.Cancelled, "Operación cancelada."));
        }
        catch (EndOfStreamException)
        {
            if (written is not null) TryDelete(written);
            return new RestoreResult(id, item, null, Err(QuarantineErrorCode.IntegrityError, "El archivo de cuarentena está incompleto."));
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            if (written is not null) TryDelete(written);
            return new RestoreResult(id, item, null, MapException(ex));
        }
    }

    public async Task<BulkResult<RestoreResult>> RestoreManyAsync(IEnumerable<Guid> ids, CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var ok = new List<BulkSuccess<RestoreResult>>();
        var failed = new List<BulkFailure>();
        foreach (var id in ids)
        {
            var r = ct.IsCancellationRequested
                ? new RestoreResult(id, Get(id), null, Err(QuarantineErrorCode.Cancelled, "Operación cancelada."))
                : await RestoreAsync(id, ct).ConfigureAwait(false);
            var target = r.Item?.OriginalPath ?? id.ToString("D");
            if (r.Success)
                ok.Add(new BulkSuccess<RestoreResult>(target, r));
            else
                failed.Add(new BulkFailure(target, r.Item, r.Error!.Code, r.Error.Message));
        }
        return new BulkResult<RestoreResult>(ok, failed);
    }

    // ---------- Eliminar / vaciar ----------

    public DeleteResult Delete(Guid id)
    {
        var item = Get(id);
        if (item is null)
            return new DeleteResult(id, null, Err(QuarantineErrorCode.NotFound, "El elemento ya no está en la cuarentena."));
        var (data, meta, _) = PathsFor(id);
        try
        {
            // Primero el json: el elemento desaparece de la lista de forma atómica.
            File.Delete(meta);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            return new DeleteResult(id, item, MapException(ex));
        }
        TryDelete(data); // si queda, es un huérfano que limpia Cleanup()
        return new DeleteResult(id, item, null);
    }

    public BulkResult<DeleteResult> DeleteMany(IEnumerable<Guid> ids)
    {
        ArgumentNullException.ThrowIfNull(ids);
        var ok = new List<BulkSuccess<DeleteResult>>();
        var failed = new List<BulkFailure>();
        foreach (var id in ids)
        {
            var r = Delete(id);
            var target = r.Item?.OriginalPath ?? id.ToString("D");
            if (r.Success)
                ok.Add(new BulkSuccess<DeleteResult>(target, r));
            else
                failed.Add(new BulkFailure(target, r.Item, r.Error!.Code, r.Error.Message));
        }
        return new BulkResult<DeleteResult>(ok, failed);
    }

    /// <summary>Vacía la cuarentena; devuelve el resultado de cada elemento.</summary>
    public BulkResult<DeleteResult> Clear() => DeleteMany(List().Select(i => i.Id));

    // ---------- Huérfanos ----------

    /// <summary>
    /// Busca huérfanos (cgq sin json, json sin cgq, json.tmp, nombres no válidos) y borra los que tienen más de 1 hora;
    /// los recientes pueden ser una operación en curso y se conservan.
    /// </summary>
    public QuarantineCleanupResult Cleanup()
    {
        var removed = new List<string>();
        var kept = new List<string>();
        if (!System.IO.Directory.Exists(Directory))
            return new QuarantineCleanupResult(removed, kept);

        var now = _time.GetUtcNow().UtcDateTime;
        foreach (var file in System.IO.Directory.EnumerateFiles(Directory))
        {
            if (!IsOrphan(file))
                continue;
            DateTime written;
            try { written = File.GetLastWriteTimeUtc(file); }
            catch (Exception ex) when (IsIoException(ex)) { kept.Add(file); continue; }

            if (now - written < OrphanMinAge || !TryDelete(file))
                kept.Add(file);
            else
                removed.Add(file);
        }
        return new QuarantineCleanupResult(removed, kept);
    }

    private bool IsOrphan(string file)
    {
        var name = Path.GetFileName(file);
        if (name.EndsWith(TmpExt, StringComparison.OrdinalIgnoreCase))
            return true;
        if (name.EndsWith(DataExt, StringComparison.OrdinalIgnoreCase))
        {
            var stem = name[..^DataExt.Length];
            return !TryParseId(stem, out var id) || TryLoad(id) is null;
        }
        if (name.EndsWith(MetaExt, StringComparison.OrdinalIgnoreCase))
        {
            var stem = name[..^MetaExt.Length];
            return !TryParseId(stem, out var id) || TryLoad(id) is null;
        }
        return false; // archivos ajenos: no se tocan
    }

    // ---------- Auxiliares ----------

    private (string data, string meta, string tmp) PathsFor(Guid id)
    {
        var stem = Path.Combine(Directory, id.ToString("D"));
        return (stem + DataExt, stem + MetaExt, stem + TmpExt);
    }

    private QuarantineItem? TryLoad(Guid id)
    {
        var (data, meta, _) = PathsFor(id);
        if (!File.Exists(meta) || !File.Exists(data))
            return null;
        try
        {
            var item = JsonSerializer.Deserialize(File.ReadAllBytes(meta), QuarantineJsonContext.Default.QuarantineItem);
            return item is not null && item.Id == id && !string.IsNullOrEmpty(item.Sha256) ? item : null;
        }
        catch (Exception ex) when (ex is JsonException || IsIoException(ex))
        {
            return null;
        }
    }

    private static async Task WriteMetaAsync(string path, QuarantineItem item, CancellationToken ct)
    {
        await using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.None, 4096, useAsync: true);
        await JsonSerializer.SerializeAsync(fs, item, QuarantineJsonContext.Default.QuarantineItem, ct).ConfigureAwait(false);
        await fs.FlushAsync(ct).ConfigureAwait(false);
        fs.Flush(flushToDisk: true);
    }

    /// <summary>Copia aplicando XOR (simétrico) y calcula el SHA-256 del lado en claro. Memoria constante.</summary>
    /// <param name="plainIsInput">true al ofuscar (la entrada está en claro); false al restaurar.</param>
    private static async Task<(string sha, long size)> CopyXorAsync(
        Stream input, Stream output, byte[] key, bool plainIsInput, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = new byte[BufferSize];
        long offset = 0;
        int read;
        while ((read = await input.ReadAsync(buffer, ct).ConfigureAwait(false)) > 0)
        {
            if (plainIsInput)
                hash.AppendData(buffer, 0, read);
            Xor(buffer.AsSpan(0, read), key, offset);
            if (!plainIsInput)
                hash.AppendData(buffer, 0, read);
            await output.WriteAsync(buffer.AsMemory(0, read), ct).ConfigureAwait(false);
            offset += read;
        }
        return (Convert.ToHexStringLower(hash.GetHashAndReset()), offset);
    }

    private static void Xor(Span<byte> data, ReadOnlySpan<byte> key, long offset)
    {
        var k = (int)(offset % key.Length);
        for (var i = 0; i < data.Length; i++)
        {
            data[i] ^= key[k];
            if (++k == key.Length) k = 0;
        }
    }

    /// <summary>Abre el destino sin sobrescribir: "nombre.ext", "nombre (restaurado).ext", "nombre (restaurado 2).ext"…</summary>
    private static FileStream OpenFreeDestination(string original, out string path)
    {
        var dir = Path.GetDirectoryName(original) ?? "";
        var ext = Path.GetExtension(original);
        var stem = Path.GetFileNameWithoutExtension(original);
        if (stem.Length == 0) { stem = Path.GetFileName(original); ext = ""; } // p. ej. ".bashrc"

        for (var n = 0; n < 10_000; n++)
        {
            path = n switch
            {
                0 => original,
                1 => Path.Combine(dir, $"{stem} (restaurado){ext}"),
                _ => Path.Combine(dir, $"{stem} (restaurado {n}){ext}"),
            };
            if (File.Exists(path) || System.IO.Directory.Exists(path))
                continue;
            try
            {
                return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, BufferSize, useAsync: true);
            }
            catch (IOException) when (File.Exists(path))
            {
                // Otro proceso lo creó entre medio: probar el siguiente nombre.
            }
        }
        throw new IOException("No se encontró un nombre libre para restaurar el archivo.");
    }

    private static QuarantineError? TryDeleteOriginal(string source)
    {
        FileAttributes? oldAttrs = null;
        try
        {
            var attrs = File.GetAttributes(source);
            if (OperatingSystem.IsWindows() && attrs.HasFlag(FileAttributes.ReadOnly))
            {
                oldAttrs = attrs;
                File.SetAttributes(source, attrs & ~FileAttributes.ReadOnly);
            }
            File.Delete(source);
            if (File.Exists(source))
                return Err(QuarantineErrorCode.Locked, "El archivo sigue existiendo tras borrarlo (en uso por otro proceso).");
            return null;
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            if (oldAttrs is { } a)
            {
                try { File.SetAttributes(source, a); } catch (Exception e) when (IsIoException(e)) { }
            }
            return MapException(ex);
        }
    }

    private bool IsInsideStore(string fullPath)
    {
        var root = Path.TrimEndingDirectorySeparator(Directory) + Path.DirectorySeparatorChar;
        var cmp = OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;
        return fullPath.StartsWith(root, cmp);
    }

    private static bool IsIoException(Exception ex) =>
        ex is IOException or UnauthorizedAccessException or System.Security.SecurityException;

    internal static QuarantineError MapException(Exception ex)
    {
        const int sharingViolation = 32, lockViolation = 33;
        return ex switch
        {
            FileNotFoundException or DirectoryNotFoundException =>
                Err(QuarantineErrorCode.NotFound, "El archivo ya no existe."),
            UnauthorizedAccessException or System.Security.SecurityException =>
                Err(QuarantineErrorCode.AccessDenied, $"Acceso denegado: {ex.Message}"),
            IOException io when (io.HResult & 0xFFFF) is sharingViolation or lockViolation =>
                Err(QuarantineErrorCode.Locked, $"El archivo está en uso por otro proceso: {ex.Message}"),
            _ => Err(QuarantineErrorCode.IoError, $"Error de E/S: {ex.Message}"),
        };
    }

    private static QuarantineError Err(QuarantineErrorCode code, string message) => new(code, message);

    private static QuarantineResult Fail(string path, QuarantineErrorCode code, string message) =>
        new(path, null, Err(code, message));

    private static bool TryDelete(string path)
    {
        try
        {
            File.Delete(path);
            return !File.Exists(path);
        }
        catch (Exception ex) when (IsIoException(ex))
        {
            return false;
        }
    }

    private static void RemoveQuietly(params string[] paths)
    {
        foreach (var p in paths)
            TryDelete(p);
    }
}
