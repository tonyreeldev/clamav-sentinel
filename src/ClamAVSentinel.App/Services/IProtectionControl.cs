using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.RealTime;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Lo que las pantallas leen y piden a la protección continua (tarjeta del panel, ajustes, programador). Lo implementa
/// <see cref="ProtectionService"/>; las pruebas y las capturas usan uno falso.
/// </summary>
public interface IProtectionControl
{
    /// <summary>Cambió algo que se muestra. Puede llegar desde cualquier hilo.</summary>
    event EventHandler? Changed;

    ProtectionStatus? Status { get; }
    ProtectionModeDecision? Decision { get; }
    bool AntivirusLost { get; }
    RealTimeState RealTimeState { get; }
    DateTimeOffset? RealTimePausedUntil { get; }
    string? RealTimeReason { get; }
    IReadOnlyList<string> WatchedFolders { get; }

    /// <summary>Carpetas pedidas que no existen (modo avanzado).</summary>
    IReadOnlyList<string> MissingFolders { get; }

    /// <summary>Totales de la sesión del tiempo real (modo avanzado).</summary>
    RealTimeCounters RealTimeCounters { get; }

    /// <summary>Archivos esperando análisis (modo avanzado).</summary>
    int RealTimeQueueLength { get; }
    bool IsDevelopment { get; }

    void PauseRealTime(TimeSpan duration);
    void ResumeRealTime();
    Task RetryRealTimeAsync();

    /// <summary>"Ejecutar ahora" de un análisis programado. Devuelve el error o null.</summary>
    Task<string?> StartScheduledAsync(Guid id);
}
