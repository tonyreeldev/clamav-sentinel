using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Quarantine;

namespace ClamAVSentinel.Core.Scanning;

public enum ScanType
{
    /// <summary>Carpetas comunes del usuario (las mismas en la app y en el programado).</summary>
    Quick,

    /// <summary>Unidades locales fijas (Windows) o "/" y volúmenes locales (macOS).</summary>
    Full,

    /// <summary>Archivos o carpetas elegidos.</summary>
    Custom,
}

public enum ScanState
{
    Pending,
    Running,
    Paused,
    Cancelling,
    Completed,
    Cancelled,
    Failed,
}

/// <summary>Motor que hizo el análisis.</summary>
public enum ScanEngineKind
{
    None,
    Clamd,
    Clamscan,
}

/// <summary>Qué analizar. Usar las fábricas para no olvidar nada.</summary>
public sealed record ScanRequest
{
    public ScanType Type { get; init; }

    /// <summary>Solo para <see cref="ScanType.Custom"/>.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    /// <summary>false = solo el primer nivel de las carpetas elegidas (análisis personalizado).</summary>
    public bool Recursive { get; init; } = true;

    /// <summary>Lanzado por el programador: el historial lo marca como programado.</summary>
    public bool Scheduled { get; init; }

    /// <summary>
    /// Cuarentena automática de este análisis; null = el ajuste general. Los programados la fijan con su acción
    /// ("cuarentena" o "solo informar").
    /// </summary>
    public bool? AutoQuarantine { get; init; }

    public static ScanRequest Quick(bool scheduled = false) => new() { Type = ScanType.Quick, Scheduled = scheduled };

    public static ScanRequest Full(bool scheduled = false) => new() { Type = ScanType.Full, Scheduled = scheduled };

    public static ScanRequest Custom(IEnumerable<string> paths, bool recursive = true, bool scheduled = false) =>
        new() { Type = ScanType.Custom, Paths = paths.ToList(), Recursive = recursive, Scheduled = scheduled };

    public HistoryScanType HistoryType => Scheduled
        ? HistoryScanType.Scheduled
        : Type switch
        {
            ScanType.Quick => HistoryScanType.Quick,
            ScanType.Full => HistoryScanType.Full,
            _ => HistoryScanType.Custom,
        };
}

/// <summary>Archivo encontrado por el recorrido.</summary>
/// <param name="IsCloudPlaceholder">Archivo solo en la nube (OneDrive…): leerlo lo descargaría, así que se omite.</param>
public readonly record struct ScanFileEntry(string Path, long Length, bool IsCloudPlaceholder = false);

/// <summary>Amenaza detectada.</summary>
public sealed record ScanDetection(string Path, string Signature, Severity Severity);

/// <summary>Error de un archivo o carpeta (ruta vacía si es general).</summary>
public sealed record ScanError(string Path, string Message);

/// <summary>Archivo no analizado y por qué (tamaño, límite de clamd, solo en la nube). Nunca cuenta como limpio.</summary>
public sealed record ScanSkip(string Path, string Reason);

/// <summary>Foto del progreso de una sesión.</summary>
/// <param name="EstimatedTotal">Total contado en segundo plano; null hasta que se conoce.</param>
/// <param name="EstimatedRemaining">Solo cuando se conoce el total y hay velocidad.</param>
public sealed record ScanProgress(
    Guid SessionId,
    ScanState State,
    string? CurrentFile,
    int FilesScanned,
    int? EstimatedTotal,
    double FilesPerSecond,
    int ThreatsFound,
    int Skipped,
    int Errors,
    TimeSpan Elapsed,
    TimeSpan? EstimatedRemaining);

public sealed class ScanStateChangedEventArgs(Guid sessionId, ScanState state) : EventArgs
{
    public Guid SessionId { get; } = sessionId;

    public ScanState State { get; } = state;
}

public sealed class ScanDetectionEventArgs(Guid sessionId, ScanDetection detection) : EventArgs
{
    public Guid SessionId { get; } = sessionId;

    public ScanDetection Detection { get; } = detection;
}

/// <summary>Resultado final de una sesión.</summary>
public sealed record ScanResult
{
    public required Guid Id { get; init; }

    public required ScanRequest Request { get; init; }

    public ScanType Type => Request.Type;

    public ScanEngineKind Engine { get; init; }

    /// <summary>Por qué se usó clamscan en vez de clamd (texto para el usuario), o null.</summary>
    public string? FallbackReason { get; init; }

    /// <summary>Completed, Cancelled o Failed.</summary>
    public ScanState State { get; init; }

    /// <summary>Motivo del fallo general, si <see cref="State"/> es Failed.</summary>
    public string? FailureMessage { get; init; }

    public int FilesScanned { get; init; }

    public int ThreatsFound => Detections.Count;

    public int Skipped { get; init; }

    public int Errors { get; init; }

    public IReadOnlyList<ScanDetection> Detections { get; init; } = [];

    /// <summary>Hasta <see cref="ScanSession.MaxListedItems"/>; el total está en <see cref="Skipped"/>.</summary>
    public IReadOnlyList<ScanSkip> SkippedFiles { get; init; } = [];

    /// <summary>Hasta <see cref="ScanSession.MaxListedItems"/>; el total está en <see cref="Errors"/>.</summary>
    public IReadOnlyList<ScanError> ErrorList { get; init; } = [];

    public DateTimeOffset StartedAt { get; init; }

    public DateTimeOffset FinishedAt { get; init; }

    public Guid? LogId { get; init; }

    /// <summary>Resultado por elemento de la cuarentena automática; null si no se aplicó.</summary>
    public BulkResult<QuarantineResult>? Quarantine { get; init; }

    /// <summary>Estado que se guardó en el historial.</summary>
    public HistoryStatus Status { get; init; }

    /// <summary>Limpio de verdad: terminó, sin amenazas, omitidos ni errores.</summary>
    public bool IsClean => State == ScanState.Completed && ThreatsFound == 0 && Skipped == 0 && Errors == 0;
}
