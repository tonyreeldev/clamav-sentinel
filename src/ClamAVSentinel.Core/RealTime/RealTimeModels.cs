using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.RealTime;

/// <summary>Estado real del tiempo real (lo que muestra el interruptor; spec 5.1).</summary>
public enum RealTimeState
{
    Off,
    Starting,
    Active,
    Error,
}

/// <summary>Tipos de aviso que no cambian el estado pero conviene mostrar.</summary>
public enum RealTimeWarningKind
{
    /// <summary>Alguna carpeta configurada no existe y no se vigila.</summary>
    FolderMissing,

    /// <summary>La cola llegó al tope y se descartaron archivos.</summary>
    QueueFull,

    /// <summary>El SO perdió avisos (buffer desbordado); se reanaliza lo reciente de esa carpeta.</summary>
    BufferOverflow,
}

/// <summary>Qué vigilar y cómo. Se toma al activar; para aplicar ajustes nuevos se vuelve a llamar a StartAsync.</summary>
public sealed record RealTimeConfig
{
    /// <summary>Carpetas pedidas (las que no existan se informan y no se vigilan).</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];

    public RealTimeLevel Level { get; init; } = RealTimeLevel.Balanced;

    /// <summary>Ajuste general de cuarentena automática; se suma a lo que pida el nivel.</summary>
    public bool AutoQuarantine { get; init; }

    /// <summary>Exclusiones del usuario (mismo formato que <see cref="Exclusions.ExclusionMatcher"/>).</summary>
    public IReadOnlyList<string> Exclusions { get; init; } = [];

    /// <summary>Archivos mayores se omiten (se anotan en el log y en el resumen).</summary>
    public int MaxFileSizeMb { get; init; } = 400;

    /// <summary>
    /// Configuración a partir de los ajustes y del modo efectivo ya resuelto (complemento o suite).
    /// </summary>
    public static RealTimeConfig FromSettings(AppSettings settings, ProtectionModeSetting effectiveMode)
    {
        ArgumentNullException.ThrowIfNull(settings);
        return new RealTimeConfig
        {
            Folders = RealTimeFolders.For(effectiveMode, settings.RealTime.ExtraFolders),
            Level = settings.RealTime.Level,
            AutoQuarantine = settings.AutoQuarantine,
            Exclusions = settings.Exclusions,
            MaxFileSizeMb = settings.MaxFileSizeMb,
        };
    }
}

/// <summary>Tiempos y límites. Todos inyectables para que las pruebas no esperen de verdad.</summary>
public sealed record RealTimeTimings
{
    /// <summary>Calma por ruta: se analiza cuando lleva este tiempo sin cambios (descargas a medio escribir).</summary>
    public TimeSpan QuietPeriod { get; init; } = TimeSpan.FromSeconds(2);

    /// <summary>Primera espera tras un archivo bloqueado; se duplica en cada intento (1, 2, 4, 8, 16 s).</summary>
    public TimeSpan RetryBaseDelay { get; init; } = TimeSpan.FromSeconds(1);

    public int MaxRetries { get; init; } = 5;

    /// <summary>
    /// Ventana de "archivo reciente": tras un desborde se reanaliza lo modificado en este tiempo, y un archivo nuevo
    /// sigue contando sus escrituras durante este tiempo aunque el nivel no reanalice al modificar.
    /// </summary>
    public TimeSpan RecentWindow { get; init; } = TimeSpan.FromMinutes(5);

    /// <summary>Tope de la cola; por encima se descarta con aviso.</summary>
    public int MaxQueue { get; init; } = 5000;

    /// <summary>Espera entre intentos de preparar el motor si falla.</summary>
    public TimeSpan EngineRetryDelay { get; init; } = TimeSpan.FromSeconds(15);

    /// <summary>Periodo del resumen en el historial (una línea por periodo, no una por archivo).</summary>
    public TimeSpan SummaryPeriod { get; init; } = TimeSpan.FromHours(1);
}

/// <summary>Dependencias del tiempo real. La app le pasa el mismo proveedor de clamd que usa para los análisis.</summary>
/// <param name="Scanners">Prepara (o arranca) clamd y entrega el escáner.</param>
/// <param name="History">Detecciones y resumen por hora.</param>
/// <param name="LogsDirectory">Carpeta de logs (categoría "realtime").</param>
public sealed record RealTimeEnvironment(IFileScannerProvider Scanners, HistoryStore History, string LogsDirectory)
{
    /// <summary>Necesaria para la cuarentena; si falta, la detección se informa con error.</summary>
    public QuarantineService? Quarantine { get; init; }

    /// <summary>Exclusiones fijas además de las del usuario (la carpeta de cuarentena, siempre).</summary>
    public IReadOnlyList<string> AlwaysExcluded { get; init; } = [];

    public TimeProvider Time { get; init; } = TimeProvider.System;

    public RealTimeTimings Timings { get; init; } = new();

    /// <summary>Entorno estándar: logs de la app y la carpeta de datos de la app (con la cuarentena) excluida.</summary>
    public static RealTimeEnvironment Create(
        AppPaths paths, HistoryStore history, IFileScannerProvider scanners, QuarantineService? quarantine)
    {
        ArgumentNullException.ThrowIfNull(paths);
        return new RealTimeEnvironment(scanners, history, paths.LogsDir)
        {
            Quarantine = quarantine,
            AlwaysExcluded = [paths.QuarantineDir, paths.Root],
        };
    }
}

/// <summary>Cambio de estado; <see cref="Reason"/> explica el error (o null).</summary>
public sealed class RealTimeStateChangedEventArgs(RealTimeState state, string? reason, DateTimeOffset? pausedUntil) : EventArgs
{
    public RealTimeState State { get; } = state;

    public string? Reason { get; } = reason;

    /// <summary>Hasta cuándo está en pausa (hora UTC), o null.</summary>
    public DateTimeOffset? PausedUntil { get; } = pausedUntil;
}

/// <summary>
/// Amenaza encontrada. La app decide la notificación: "bloqueado" solo si <see cref="Quarantined"/>; si no,
/// "detectado" (y si <see cref="Error"/> no es null, que no se pudo aislar).
/// </summary>
public sealed class RealTimeThreatEventArgs(string path, string signature, bool quarantined, string? error) : EventArgs
{
    public string Path { get; } = path;

    public string Signature { get; } = signature;

    public bool Quarantined { get; } = quarantined;

    /// <summary>Motivo si se pidió cuarentena y falló; null si no se pidió o salió bien.</summary>
    public string? Error { get; } = error;
}

/// <summary>Aviso para el usuario (texto ya traducido).</summary>
public sealed class RealTimeWarningEventArgs(RealTimeWarningKind kind, string message) : EventArgs
{
    public RealTimeWarningKind Kind { get; } = kind;

    public string Message { get; } = message;
}

/// <summary>Contadores desde la última activación.</summary>
/// <param name="Gone">Archivos que desaparecieron antes de analizarlos (p. ej. los borró otro antivirus).</param>
public sealed record RealTimeCounters(int Scanned, int Threats, int Skipped, int Errors, int Gone);
