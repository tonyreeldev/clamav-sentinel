using System.Text.Json.Serialization;

namespace ClamAVSentinel.Core.Quarantine;

/// <summary>Severidad de una amenaza, deducida del nombre de la firma.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<Severity>))]
public enum Severity
{
    Malware,
    Pua,
    Heuristic,
    Unknown,
}

public static class ThreatSeverity
{
    /// <summary>"PUA." → Pua, "Heuristics." → Heuristic, vacío → Unknown, el resto → Malware.</summary>
    public static Severity FromSignature(string? signature)
    {
        if (string.IsNullOrWhiteSpace(signature))
            return Severity.Unknown;
        var s = signature.Trim();
        if (s.StartsWith("PUA.", StringComparison.OrdinalIgnoreCase))
            return Severity.Pua;
        if (s.StartsWith("Heuristics.", StringComparison.OrdinalIgnoreCase))
            return Severity.Heuristic;
        return Severity.Malware;
    }
}

/// <summary>Elemento en cuarentena (metadatos de <c>&lt;id&gt;.json</c>).</summary>
/// <param name="Sha256">SHA-256 en hexadecimal minúsculo de los bytes ORIGINALES.</param>
public sealed record QuarantineItem(
    Guid Id,
    string OriginalPath,
    string ThreatName,
    Severity Severity,
    string Sha256,
    long Size,
    DateTimeOffset QuarantinedAt);

public enum QuarantineErrorCode
{
    NotFound,
    AccessDenied,
    Locked,
    IoError,
    IntegrityError,
    Cancelled,
}

/// <summary>Error legible para el usuario con su código.</summary>
public sealed record QuarantineError(QuarantineErrorCode Code, string Message);

/// <summary>Resultado de poner un archivo en cuarentena.</summary>
public sealed record QuarantineResult(string SourcePath, QuarantineItem? Item, QuarantineError? Error)
{
    public bool Success => Error is null && Item is not null;
}

/// <summary>Resultado de restaurar; <see cref="RestoredPath"/> es la ruta real (puede llevar "(restaurado)").</summary>
public sealed record RestoreResult(Guid Id, QuarantineItem? Item, string? RestoredPath, QuarantineError? Error, string? Warning = null)
{
    public bool Success => Error is null && RestoredPath is not null;
}

/// <summary>Resultado de eliminar un elemento de la cuarentena.</summary>
public sealed record DeleteResult(Guid Id, QuarantineItem? Item, QuarantineError? Error)
{
    public bool Success => Error is null;
}

/// <summary>Elemento que salió bien en un lote: objetivo (ruta o id) + resultado completo.</summary>
public sealed record BulkSuccess<T>(string Target, T Outcome);

/// <summary>Elemento que falló en un lote: objetivo, elemento si se conoce, código y motivo.</summary>
public sealed record BulkFailure(string Target, QuarantineItem? Item, QuarantineErrorCode Code, string Message);

/// <summary>Resultado de una acción masiva, siempre por elemento.</summary>
public sealed class BulkResult<T>
{
    public BulkResult(IReadOnlyList<BulkSuccess<T>> succeeded, IReadOnlyList<BulkFailure> failed)
    {
        Succeeded = succeeded;
        Failed = failed;
    }

    public IReadOnlyList<BulkSuccess<T>> Succeeded { get; }
    public IReadOnlyList<BulkFailure> Failed { get; }
    public int Total => Succeeded.Count + Failed.Count;
    public bool AllSucceeded => Failed.Count == 0;
}

/// <summary>Huérfanos encontrados por <c>Cleanup</c>: borrados y los que se conservaron (recientes o sin poder borrar).</summary>
public sealed record QuarantineCleanupResult(IReadOnlyList<string> Removed, IReadOnlyList<string> Kept);

[JsonSourceGenerationOptions(WriteIndented = true, PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase)]
[JsonSerializable(typeof(QuarantineItem))]
internal sealed partial class QuarantineJsonContext : JsonSerializerContext;
