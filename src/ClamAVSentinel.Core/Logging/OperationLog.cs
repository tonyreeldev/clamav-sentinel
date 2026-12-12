using System.Globalization;
using System.Text;

namespace ClamAVSentinel.Core.Logging;

/// <summary>Log de una operación: <c>logs/&lt;categoría&gt;/&lt;id&gt;.log</c>, una línea con hora UTC por mensaje.</summary>
public sealed class OperationLog : IDisposable
{
    private static readonly UTF8Encoding Utf8 = new(encoderShouldEmitUTF8Identifier: false);

    private readonly object _gate = new();
    private readonly StreamWriter _writer;
    private bool _disposed;

    private OperationLog(Guid id, string category, string path)
    {
        Id = id;
        Category = category;
        FilePath = path;
        // FileShare.Read: la UI puede abrir el log mientras la operación sigue escribiendo.
        var fs = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.Read);
        _writer = new StreamWriter(fs, Utf8) { AutoFlush = true };
    }

    public Guid Id { get; }

    public string Category { get; }

    public string FilePath { get; }

    public static OperationLog Create(string logsDir, string category)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(logsDir);
        if (!IsValidCategory(category))
            throw new ArgumentException("Categoría de log no válida.", nameof(category));

        var dir = Path.Combine(logsDir, category);
        Directory.CreateDirectory(dir);
        var id = Guid.NewGuid();
        return new OperationLog(id, category, Path.Combine(dir, FileName(id)));
    }

    public void Write(string message)
    {
        var stamp = DateTimeOffset.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss.fff'Z'", CultureInfo.InvariantCulture);
        lock (_gate)
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            // Los saltos de línea del mensaje se sangran para que cada entrada empiece con su hora.
            _writer.Write($"[{stamp}] {message.ReplaceLineEndings("\n    ")}\n");
        }
    }

    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
                return;
            _disposed = true;
            _writer.Dispose();
        }
    }

    /// <summary>
    /// Lee un log. El id debe ser un GUID: nunca se acepta como parte de una ruta. Devuelve null si el id o la
    /// categoría no son válidos o si el archivo no existe.
    /// </summary>
    public static string? Read(string logsDir, string category, string id)
    {
        if (!TryParseId(id, out var guid) || !IsValidCategory(category))
            return null;

        var path = Path.Combine(logsDir, category, FileName(guid));
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            using var reader = new StreamReader(fs, Utf8);
            return reader.ReadToEnd();
        }
        catch (FileNotFoundException)
        {
            return null;
        }
        catch (DirectoryNotFoundException)
        {
            return null;
        }
    }

    public static bool IsValidId(string? id) => TryParseId(id, out _);

    /// <summary>Categoría = un único nombre de carpeta sencillo (letras, dígitos, '-' y '_').</summary>
    public static bool IsValidCategory(string? category) =>
        !string.IsNullOrEmpty(category) && category.Length <= 64 &&
        category.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    private static bool TryParseId(string? id, out Guid guid)
    {
        guid = Guid.Empty;
        // Formato "D" estricto: sin llaves, espacios ni otros formatos que puedan esconder algo raro.
        return id is { Length: 36 } && Guid.TryParseExact(id, "D", out guid) && guid != Guid.Empty;
    }

    private static string FileName(Guid id) => id.ToString("D") + ".log";
}
