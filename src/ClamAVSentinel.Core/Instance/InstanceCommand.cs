using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClamAVSentinel.Core.Instance;

/// <summary>Qué le pide la segunda instancia a la que ya está abierta.</summary>
public enum InstanceCommandKind
{
    /// <summary>Mostrar y traer al frente la ventana principal.</summary>
    Show,

    /// <summary>Ejecutar el escaneo programado <see cref="InstanceCommand.Id"/> (<c>--scheduled &lt;id&gt;</c>).</summary>
    ScanScheduled,

    /// <summary>Analizar <see cref="InstanceCommand.Paths"/> (menú contextual, arrastrar al ícono).</summary>
    ScanPaths,

    /// <summary>Cerrar la app como "Salir" (<c>--exit</c>; lo usa el desinstalador para apagar también clamd).</summary>
    Exit,
}

/// <summary>
/// Mensaje del canal local entre instancias (plan etapa 2, tarea 4). Viaja como JSON de una línea en camelCase, p. ej.
/// <c>{"kind":"scan-paths","paths":["C:\\Mis cosas"]}</c>. Se crea con <see cref="Show"/>, <see cref="ScanScheduled"/>
/// o <see cref="ScanPaths"/> y se lee con <see cref="TryParse"/>, que nunca lanza.
/// </summary>
public sealed record InstanceCommand
{
    /// <summary>Tope de un mensaje en bytes UTF-8 (sin el salto de línea). Lo que lo supere se descarta.</summary>
    public const int MaxMessageBytes = 64 * 1024;

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        WriteIndented = false,
    };

    private InstanceCommand(InstanceCommandKind kind, Guid? id, IReadOnlyList<string>? paths)
    {
        Kind = kind;
        Id = id;
        Paths = paths;
    }

    public InstanceCommandKind Kind { get; }

    /// <summary>Id del escaneo programado; solo en <see cref="InstanceCommandKind.ScanScheduled"/>.</summary>
    public Guid? Id { get; }

    /// <summary>Rutas a analizar; solo en <see cref="InstanceCommandKind.ScanPaths"/>.</summary>
    public IReadOnlyList<string>? Paths { get; }

    public static InstanceCommand Show() => new(InstanceCommandKind.Show, null, null);

    public static InstanceCommand Exit() => new(InstanceCommandKind.Exit, null, null);

    public static InstanceCommand ScanScheduled(Guid id)
    {
        if (id == Guid.Empty)
            throw new ArgumentException("El id del escaneo programado no puede ser vacío.", nameof(id));
        return new(InstanceCommandKind.ScanScheduled, id, null);
    }

    public static InstanceCommand ScanPaths(IEnumerable<string> paths)
    {
        ArgumentNullException.ThrowIfNull(paths);
        var list = paths.ToArray();
        if (list.Length == 0 || list.Any(string.IsNullOrWhiteSpace))
            throw new ArgumentException("Hace falta al menos una ruta y ninguna puede estar vacía.", nameof(paths));
        return new(InstanceCommandKind.ScanPaths, null, list);
    }

    /// <summary>JSON de una línea, sin salto final.</summary>
    public string ToJson() =>
        JsonSerializer.Serialize(new Wire { Kind = KindToWire(Kind), Id = Id, Paths = Paths?.ToList<string?>() }, JsonOptions);

    /// <summary>
    /// Lee un mensaje. Devuelve false, sin lanzar, si es nulo, vacío, supera <see cref="MaxMessageBytes"/>, no es JSON,
    /// el tipo falta o es desconocido, o le faltan los datos que exige su tipo.
    /// </summary>
    public static bool TryParse(string? line, out InstanceCommand? command)
    {
        command = null;
        if (string.IsNullOrWhiteSpace(line) || Encoding.UTF8.GetByteCount(line) > MaxMessageBytes)
            return false;

        Wire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<Wire>(line, JsonOptions);
        }
        catch (Exception ex) when (ex is JsonException or NotSupportedException or ArgumentException)
        {
            return false;
        }

        command = wire?.Kind switch
        {
            "show" => Show(),
            "exit" => Exit(),
            "scan-scheduled" when wire.Id is { } id && id != Guid.Empty => new(InstanceCommandKind.ScanScheduled, id, null),
            "scan-paths" when wire.Paths is { Count: > 0 } p && !p.Any(string.IsNullOrWhiteSpace) =>
                new(InstanceCommandKind.ScanPaths, null, p.Select(x => x!).ToArray()),
            _ => null,
        };
        return command is not null;
    }

    private static string KindToWire(InstanceCommandKind kind) => kind switch
    {
        InstanceCommandKind.Show => "show",
        InstanceCommandKind.ScanScheduled => "scan-scheduled",
        InstanceCommandKind.ScanPaths => "scan-paths",
        InstanceCommandKind.Exit => "exit",
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };

    /// <summary>Forma del mensaje en el canal; separada del record para validar a mano lo que llegue.</summary>
    private sealed class Wire
    {
        public string? Kind { get; set; }

        public Guid? Id { get; set; }

        public List<string?>? Paths { get; set; }
    }

    /// <summary>Igualdad por valor también en <see cref="Paths"/> (el record compararía la referencia de la lista).</summary>
    public bool Equals(InstanceCommand? other) =>
        other is not null
        && Kind == other.Kind
        && Id == other.Id
        && (Paths ?? []).SequenceEqual(other.Paths ?? [], StringComparer.Ordinal)
        && (Paths is null) == (other.Paths is null);

    public override int GetHashCode() => HashCode.Combine(Kind, Id, Paths?.Count);
}
