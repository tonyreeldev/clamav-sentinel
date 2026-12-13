namespace ClamAVSentinel.Core.Settings;

public enum AppTheme
{
    System,
    Light,
    Dark,
}

/// <summary>Posición y tamaño de la ventana principal para restaurarla al abrir.</summary>
public sealed record WindowPlacement
{
    public int X { get; init; }

    public int Y { get; init; }

    public double Width { get; init; }

    public double Height { get; init; }

    public bool Maximized { get; init; }

    /// <summary>Pantalla donde estaba; si ya no existe la app centra la ventana en la principal.</summary>
    public string? ScreenName { get; init; }
}

/// <summary>
/// Ajustes de la app (etapa 2: esquema 2; un archivo de la versión 1 carga con los valores por defecto de lo nuevo). Inmutable: los cambios se hacen con <c>with</c> y se guardan con <see cref="SettingsStore"/>.
/// </summary>
public sealed record AppSettings
{
    public const int CurrentSchemaVersion = 2;

    public static AppSettings Default { get; } = new();

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public AppTheme Theme { get; init; } = AppTheme.System;

    /// <summary>"" = seguir el idioma del sistema; si no, "es" o "en".</summary>
    public string Language { get; init; } = "";

    public IReadOnlyList<string> Exclusions { get; init; } = [];

    public bool ScanArchives { get; init; } = true;

    public bool DetectPua { get; init; } = true;

    public bool HeuristicAlerts { get; init; } = true;

    public int MaxFileSizeMb { get; init; } = 400;

    public int MaxScanSizeMb { get; init; } = 1024;

    public int ScanConnections { get; init; } = 4;

    /// <summary>
    /// Mover lo detectado a cuarentena sin preguntar (por defecto sí, en los dos modos; false = preguntar). Desde la
    /// cuarentena se puede restaurar.
    /// </summary>
    public bool AutoQuarantine { get; init; } = true;

    public bool AdvancedMode { get; init; }

    public WindowPlacement? WindowPlacement { get; init; }

    public ProtectionModeSetting ProtectionMode { get; init; } = ProtectionModeSetting.Auto;

    public RealTimeSettings RealTime { get; init; } = new();

    public IReadOnlyList<ScheduledScanSettings> Schedules { get; init; } = [];

    public bool StartWithSystem { get; init; } = true;

    /// <summary>Cerrar la ventana la oculta en la bandeja; "Salir" desde la bandeja cierra de verdad.</summary>
    public bool CloseToTray { get; init; } = true;

    public NotificationSettings Notifications { get; init; } = new();

    /// <summary>Ya se propusieron los valores del modo suite (<see cref="ProtectionDefaults"/>).</summary>
    public bool SuiteDefaultsApplied { get; init; }

    /// <summary>Ya se mostró la bienvenida de la primera vez.</summary>
    public bool WelcomeShown { get; init; }

    /// <summary>Buscar firmas nuevas solo, en segundo plano.</summary>
    public bool AutoUpdateSignatures { get; init; } = true;

    /// <summary>Horas entre búsquedas automáticas de firmas (1 a 24; ClamAV bloquea a quien consulta más de una vez por hora).</summary>
    public int SignatureUpdateHours { get; init; } = 4;

    /// <summary>Buscar versiones nuevas de la app (una vez al día, en las publicaciones de GitHub).</summary>
    public bool CheckAppUpdates { get; init; } = true;

    /// <summary>
    /// Claves (camelCase) cuyo valor es del tipo correcto pero está fuera de rango. Se usa al importar y al cargar
    /// para rechazar solo esa clave y conservar el resto.
    /// </summary>
    internal IEnumerable<string> InvalidKeys()
    {
        if (MaxFileSizeMb is < 1 or > 1_048_576) yield return "maxFileSizeMb";
        if (MaxScanSizeMb is < 1 or > 1_048_576) yield return "maxScanSizeMb";
        if (ScanConnections is < 1 or > 64) yield return "scanConnections";
        if (SignatureUpdateHours is < 1 or > 24) yield return "signatureUpdateHours";
        if (!Enum.IsDefined(Theme)) yield return "theme";
        if (WindowPlacement is { Width: <= 0 } or { Height: <= 0 }) yield return "windowPlacement";
        if (!Enum.IsDefined(ProtectionMode)) yield return "protectionMode";
        if (!Enum.IsDefined(RealTime.Level)) yield return "realTime";
        if (Schedules.Any(s => !s.IsValid) || Schedules.Select(s => s.Id).Distinct().Count() != Schedules.Count)
            yield return "schedules";
    }

    // Igualdad por contenido de la lista: el record por defecto compara referencias.
    public bool Equals(AppSettings? other) =>
        other is not null
        && SchemaVersion == other.SchemaVersion
        && Theme == other.Theme
        && Language == other.Language
        && Exclusions.SequenceEqual(other.Exclusions)
        && ScanArchives == other.ScanArchives
        && DetectPua == other.DetectPua
        && HeuristicAlerts == other.HeuristicAlerts
        && MaxFileSizeMb == other.MaxFileSizeMb
        && MaxScanSizeMb == other.MaxScanSizeMb
        && ScanConnections == other.ScanConnections
        && AutoQuarantine == other.AutoQuarantine
        && AdvancedMode == other.AdvancedMode
        && Equals(WindowPlacement, other.WindowPlacement)
        && ProtectionMode == other.ProtectionMode
        && RealTime.Equals(other.RealTime)
        && Schedules.SequenceEqual(other.Schedules)
        && StartWithSystem == other.StartWithSystem
        && CloseToTray == other.CloseToTray
        && Notifications.Equals(other.Notifications)
        && SuiteDefaultsApplied == other.SuiteDefaultsApplied
        && WelcomeShown == other.WelcomeShown
        && AutoUpdateSignatures == other.AutoUpdateSignatures
        && SignatureUpdateHours == other.SignatureUpdateHours
        && CheckAppUpdates == other.CheckAppUpdates;

    public override int GetHashCode() =>
        HashCode.Combine(Theme, Language, Exclusions.Count, MaxFileSizeMb, MaxScanSizeMb, ScanConnections, WindowPlacement);
}
