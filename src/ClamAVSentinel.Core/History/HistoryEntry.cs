namespace ClamAVSentinel.Core.History;

/// <summary>Tipo de evento del historial. Se guarda por nombre, así que añadir valores no rompe archivos viejos.</summary>
public enum HistoryKind
{
    ScanStarted,
    ScanFinished,
    Quarantined,
    Restored,
    Deleted,
    QuarantineFailed,
    SignatureUpdate,
    SignatureUpdateFailed,
    RealtimeDetection,
    ScheduledScan,
    Error,

    /// <summary>Resumen del tiempo real por periodo (una línea por hora, no una por archivo).</summary>
    RealtimeSummary,
}

public enum HistoryStatus
{
    Success,
    Warning,
    Error,
    Cancelled,
}

public enum HistoryScanType
{
    Quick,
    Full,
    Custom,
    Realtime,
    Scheduled,
}

/// <summary>Claves habituales de <see cref="HistoryEntry.Details"/>.</summary>
public static class HistoryDetailKeys
{
    public const string ThreatName = "threatName";
    public const string Path = "path";
    public const string ErrorMessage = "errorMessage";
}

/// <summary>Una línea del historial (JSON Lines).</summary>
public sealed record HistoryEntry
{
    public Guid Id { get; init; } = Guid.NewGuid();

    /// <summary>Siempre en UTC; <see cref="HistoryStore"/> lo convierte al guardar.</summary>
    public DateTimeOffset Timestamp { get; init; } = DateTimeOffset.UtcNow;

    public HistoryKind Kind { get; init; }

    public HistoryStatus Status { get; init; }

    public HistoryScanType? ScanType { get; init; }

    public int? FilesScanned { get; init; }

    public int? ThreatsFound { get; init; }

    public int? Skipped { get; init; }

    public int? Errors { get; init; }

    public Dictionary<string, string> Details { get; init; } = [];

    /// <summary>Log de la operación (<see cref="Logging.OperationLog"/>), si lo hay.</summary>
    public Guid? LogId { get; init; }
}
