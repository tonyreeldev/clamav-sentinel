using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClamAVSentinel.Core.History;

/// <summary>Resultado de una consulta: entradas (más recientes primero) y líneas ilegibles que se saltaron.</summary>
public sealed record HistoryQueryResult(IReadOnlyList<HistoryEntry> Entries, int CorruptLines);

/// <summary>
/// Historial en JSON Lines, un archivo por mes (<c>history-AAAA-MM.jsonl</c>). Toda escritura y lectura pasa por un
/// archivo de bloqueo abierto en exclusiva, porque la app y el escaneo programado (otro proceso) escriben a la vez.
/// </summary>
public sealed class HistoryStore
{
    private const string LockFileName = "history.lock";
    private const string FilePrefix = "history-";
    private const string FileExtension = ".jsonl";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter() },
    };

    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    // Serializa los hilos de esta instancia; entre instancias o procesos manda el bloqueo del archivo.
    private readonly object _gate = new();
    private readonly TimeSpan _lockTimeout;

    public HistoryStore(string historyDir, TimeSpan? lockTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(historyDir);
        HistoryDir = historyDir;
        _lockTimeout = lockTimeout ?? TimeSpan.FromSeconds(2);
    }

    public string HistoryDir { get; }

    /// <summary>Se lanza en el hilo que escribió, después de soltar el bloqueo.</summary>
    public event EventHandler<HistoryEntry>? Appended;

    public static string FileNameFor(DateTimeOffset timestamp)
    {
        var utc = timestamp.ToUniversalTime();
        return string.Create(CultureInfo.InvariantCulture, $"{FilePrefix}{utc.Year:D4}-{utc.Month:D2}{FileExtension}");
    }

    /// <summary>Añade una entrada y devuelve la versión guardada (con la fecha en UTC).</summary>
    public HistoryEntry Append(HistoryEntry entry)
    {
        ArgumentNullException.ThrowIfNull(entry);
        var stored = entry with { Timestamp = entry.Timestamp.ToUniversalTime() };
        // Una sola escritura por línea: con el bloqueo tomado no hay mezcla aunque escriban dos procesos.
        var bytes = Utf8.GetBytes(JsonSerializer.Serialize(stored, JsonOptions) + "\n");

        WithLock(() =>
        {
            var path = Path.Combine(HistoryDir, FileNameFor(stored.Timestamp));
            using var fs = new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read);
            fs.Write(bytes);
        });

        Appended?.Invoke(this, stored);
        return stored;
    }

    /// <summary>Consulta filtrada, más recientes primero. <paramref name="to"/> es inclusivo.</summary>
    public HistoryQueryResult Query(
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        IReadOnlyCollection<HistoryKind>? kinds = null,
        IReadOnlyCollection<HistoryStatus>? statuses = null,
        int? limit = null)
    {
        if (limit is <= 0)
            return new HistoryQueryResult([], 0);

        var result = new List<HistoryEntry>();
        var corrupt = 0;

        foreach (var (file, _) in MonthFiles(from, to).OrderByDescending(m => m.Month))
        {
            var lines = WithLock(() => File.Exists(file) ? ReadAllLinesShared(file) : []);
            var monthEntries = new List<HistoryEntry>();
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                    continue;
                var entry = TryParse(line);
                if (entry is null)
                {
                    corrupt++;
                    continue;
                }

                if (from is { } f && entry.Timestamp < f)
                    continue;
                if (to is { } t && entry.Timestamp > t)
                    continue;
                if (kinds is { Count: > 0 } && !kinds.Contains(entry.Kind))
                    continue;
                if (statuses is { Count: > 0 } && !statuses.Contains(entry.Status))
                    continue;
                monthEntries.Add(entry);
            }

            // Dentro del mes el orden de escritura puede no ser cronológico (dos procesos, relojes).
            result.AddRange(monthEntries.OrderByDescending(e => e.Timestamp));
            if (limit is { } max && result.Count >= max)
                return new HistoryQueryResult(result.Take(max).ToList(), corrupt);
        }

        return new HistoryQueryResult(result, corrupt);
    }

    public IReadOnlyList<HistoryEntry> Recent(int count) => Query(limit: count).Entries;

    /// <summary>Borra las entradas anteriores a <paramref name="date"/> (exclusivo). Devuelve cuántas borró.</summary>
    public int DeleteBefore(DateTimeOffset date) => Delete(null, date, inclusiveEnd: false);

    /// <summary>Borra las entradas entre <paramref name="from"/> y <paramref name="to"/>, ambos inclusivos.</summary>
    public int DeleteRange(DateTimeOffset from, DateTimeOffset to)
    {
        if (to < from)
            throw new ArgumentException("to < from", nameof(to));
        return Delete(from, to, inclusiveEnd: true);
    }

    private int Delete(DateTimeOffset? from, DateTimeOffset to, bool inclusiveEnd)
    {
        bool InRange(DateTimeOffset ts) =>
            (from is not { } f || ts >= f) && (inclusiveEnd ? ts <= to : ts < to);

        // Todo bajo un único bloqueo: nadie puede añadir una línea entre la lectura y el reemplazo.
        return WithLock(() =>
        {
            var deleted = 0;
            foreach (var (file, _) in MonthFiles(from, to))
            {
                if (!File.Exists(file))
                    continue;

                var kept = new StringBuilder();
                var removedHere = 0;
                foreach (var line in ReadAllLinesShared(file))
                {
                    if (string.IsNullOrWhiteSpace(line))
                        continue;
                    var entry = TryParse(line);
                    // Las líneas ilegibles se conservan: no se destruye lo que no se sabe leer.
                    if (entry is not null && InRange(entry.Timestamp))
                    {
                        removedHere++;
                        continue;
                    }

                    kept.Append(line).Append('\n');
                }

                if (removedHere == 0)
                    continue;

                if (kept.Length == 0)
                {
                    File.Delete(file);
                }
                else
                {
                    // Temporal + renombrado: un corte a mitad nunca deja el mes a medias.
                    var temp = file + ".tmp";
                    File.WriteAllText(temp, kept.ToString(), Utf8);
                    File.Move(temp, file, overwrite: true);
                }

                deleted += removedHere;
            }

            return deleted;
        });
    }

    private IEnumerable<(string File, DateOnly Month)> MonthFiles(DateTimeOffset? from, DateTimeOffset? to)
    {
        if (!Directory.Exists(HistoryDir))
            yield break;

        var first = from is { } f ? MonthOf(f) : DateOnly.MinValue;
        var last = to is { } t ? MonthOf(t) : DateOnly.MaxValue;

        foreach (var file in Directory.EnumerateFiles(HistoryDir, FilePrefix + "*" + FileExtension))
        {
            var name = Path.GetFileNameWithoutExtension(file)[FilePrefix.Length..];
            if (!DateOnly.TryParseExact(name, "yyyy-MM", CultureInfo.InvariantCulture, DateTimeStyles.None, out var month))
                continue;
            if (month < first || month > last)
                continue;
            yield return (file, month);
        }
    }

    private static DateOnly MonthOf(DateTimeOffset ts)
    {
        var utc = ts.ToUniversalTime();
        return new DateOnly(utc.Year, utc.Month, 1);
    }

    private static HistoryEntry? TryParse(string line)
    {
        try
        {
            return JsonSerializer.Deserialize<HistoryEntry>(line, JsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static string[] ReadAllLinesShared(string file)
    {
        using var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read);
        using var reader = new StreamReader(fs, Utf8);
        return reader.ReadToEnd().Split('\n');
    }

    private void WithLock(Action action) => WithLock(() =>
    {
        action();
        return 0;
    });

    private T WithLock<T>(Func<T> action)
    {
        lock (_gate)
        {
            Directory.CreateDirectory(HistoryDir);
            using var lockFile = AcquireFileLock();
            return action();
        }
    }

    private FileStream AcquireFileLock()
    {
        var path = Path.Combine(HistoryDir, LockFileName);
        var deadline = DateTime.UtcNow + _lockTimeout;
        var delayMs = 5;
        while (true)
        {
            try
            {
                // FileShare.None: en Windows es un bloqueo del SO; en macOS/Linux .NET usa flock exclusivo.
                return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None, 1, FileOptions.None);
            }
            catch (IOException) when (DateTime.UtcNow < deadline)
            {
                Thread.Sleep(delayMs + Random.Shared.Next(delayMs));
                delayMs = Math.Min(delayMs * 2, 50);
            }
            catch (IOException ex)
            {
                throw new TimeoutException($"No se pudo bloquear el historial en {_lockTimeout.TotalSeconds:0.#} s.", ex);
            }
        }
    }
}
