namespace ClamAVSentinel.Core.Updates;

/// <summary>Cuándo toca buscar firmas nuevas solo (función pura: fácil de probar).</summary>
public static class SignatureSchedule
{
    /// <summary>Tras un fallo se reintenta antes (sin bajar de una hora, el límite de ClamAV).</summary>
    public static readonly TimeSpan RetryAfterFailure = TimeSpan.FromHours(1);

    /// <summary>Fallos seguidos a partir de los cuales se avisa al usuario (con 4 h, cerca de medio día sin firmas).</summary>
    public const int FailuresBeforeWarning = 3;

    /// <summary>
    /// true si ya toca: nunca se intentó, o pasó el intervalo desde el último intento (una hora si falló).
    /// </summary>
    public static bool IsDue(DateTimeOffset? lastAttempt, bool lastFailed, int intervalHours, DateTimeOffset now)
    {
        if (lastAttempt is null)
            return true;
        var wait = lastFailed ? RetryAfterFailure : TimeSpan.FromHours(Math.Clamp(intervalHours, 1, 24));
        return now - lastAttempt.Value >= wait;
    }
}
