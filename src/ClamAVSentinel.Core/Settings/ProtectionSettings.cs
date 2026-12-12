using ClamAVSentinel.Core.Scanning;

namespace ClamAVSentinel.Core.Settings;

/// <summary>Modo elegido en ajustes (spec 5.0). Auto decide según la protección que ya tiene el equipo.</summary>
public enum ProtectionModeSetting
{
    Auto,
    Complement,
    Suite,
}

/// <summary>Niveles del tiempo real (mismas reglas que la v1.0.11).</summary>
public enum RealTimeLevel
{
    Balanced,
    Safe,
    Strict,
    Expert,
}

public enum ScheduleFrequency
{
    Daily,
    Weekly,
    Monthly,
}

/// <summary>Qué hacer con lo que encuentre un análisis programado.</summary>
public enum ScheduledAction
{
    Quarantine,
    ReportOnly,
}

/// <summary>Vigilancia de carpetas y unidades extraíbles.</summary>
public sealed record RealTimeSettings
{
    public bool Enabled { get; init; } = true;

    public RealTimeLevel Level { get; init; } = RealTimeLevel.Balanced;

    /// <summary>Carpetas que el usuario agrega a las del modo (complemento o suite).</summary>
    public IReadOnlyList<string> ExtraFolders { get; init; } = [];

    public bool WatchRemovableDrives { get; init; } = true;

    public bool Equals(RealTimeSettings? other) =>
        other is not null
        && Enabled == other.Enabled
        && Level == other.Level
        && ExtraFolders.SequenceEqual(other.ExtraFolders)
        && WatchRemovableDrives == other.WatchRemovableDrives;

    public override int GetHashCode() => HashCode.Combine(Enabled, Level, ExtraFolders.Count, WatchRemovableDrives);
}

/// <summary>Un análisis programado. La tarea del SO solo guarda el Id; el resto se lee de aquí al ejecutarse.</summary>
public sealed record ScheduledScanSettings
{
    public Guid Id { get; init; } = Guid.NewGuid();

    public bool Enabled { get; init; } = true;

    public ScanType Type { get; init; } = ScanType.Quick;

    /// <summary>Solo para <see cref="ScanType.Custom"/>.</summary>
    public IReadOnlyList<string> Paths { get; init; } = [];

    public ScheduleFrequency Frequency { get; init; } = ScheduleFrequency.Daily;

    /// <summary>Hora local.</summary>
    public TimeOnly Time { get; init; } = new(12, 0);

    /// <summary>Solo semanal.</summary>
    public DayOfWeek DayOfWeek { get; init; } = DayOfWeek.Monday;

    /// <summary>Solo mensual, 1-31; si el mes es más corto se usa su último día.</summary>
    public int DayOfMonth { get; init; } = 1;

    public ScheduledAction Action { get; init; } = ScheduledAction.Quarantine;

    internal bool IsValid =>
        Id != Guid.Empty
        && Enum.IsDefined(Type)
        && Enum.IsDefined(Frequency)
        && Enum.IsDefined(DayOfWeek)
        && Enum.IsDefined(Action)
        && DayOfMonth is >= 1 and <= 31
        && (Type != ScanType.Custom || Paths.Count > 0);

    public bool Equals(ScheduledScanSettings? other) =>
        other is not null
        && Id == other.Id
        && Enabled == other.Enabled
        && Type == other.Type
        && Paths.SequenceEqual(other.Paths)
        && Frequency == other.Frequency
        && Time == other.Time
        && DayOfWeek == other.DayOfWeek
        && DayOfMonth == other.DayOfMonth
        && Action == other.Action;

    public override int GetHashCode() => HashCode.Combine(Id, Frequency, Time, DayOfWeek, DayOfMonth);
}

public sealed record NotificationSettings
{
    public bool Enabled { get; init; } = true;

    /// <summary>true = solo amenazas y alertas (sin "análisis limpio").</summary>
    public bool ThreatsOnly { get; init; }
}

/// <summary>Valores que se proponen al entrar en modo suite (una sola vez, sin pisar lo que el usuario cambie después).</summary>
public static class ProtectionDefaults
{
    /// <summary>
    /// Suite: cuarentena automática y un análisis rápido diario (si no hay ninguno). Se marca para no volver a
    /// aplicarlo; complemento no cambia nada de lo que el usuario eligió.
    /// </summary>
    public static AppSettings ApplySuiteDefaults(AppSettings settings, TimeOnly? dailyAt = null)
    {
        ArgumentNullException.ThrowIfNull(settings);
        if (settings.SuiteDefaultsApplied)
            return settings;

        var schedules = settings.Schedules.Count > 0
            ? settings.Schedules
            : [new ScheduledScanSettings { Type = ScanType.Quick, Frequency = ScheduleFrequency.Daily, Time = dailyAt ?? new TimeOnly(12, 30) }];

        return settings with
        {
            AutoQuarantine = true,
            Schedules = schedules,
            SuiteDefaultsApplied = true,
        };
    }
}
