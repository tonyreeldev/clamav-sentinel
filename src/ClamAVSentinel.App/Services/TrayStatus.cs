using ClamAVSentinel.Core.RealTime;

namespace ClamAVSentinel.App.Services;

/// <summary>Color del ícono de la bandeja (spec 5.4): azul protegido, ámbar con aviso, rojo con un problema.</summary>
public enum TrayLevel
{
    Ok,
    Warning,
    Error,
}

/// <summary>Lo que hace falta para decidir el ícono; se arma con el estado real de cada servicio.</summary>
/// <param name="AntivirusLost">El antivirus del sistema estaba protegiendo y dejó de hacerlo (y no volvió).</param>
/// <param name="RealTimeEnabled">El usuario tiene el tiempo real encendido en ajustes.</param>
/// <param name="RealTimeState">Estado real del vigilante.</param>
/// <param name="RealTimePaused">En pausa ("Pausar 1 h").</param>
/// <param name="Engine">Estado del motor (clamd).</param>
/// <param name="HasSignatures">Hay firmas descargadas.</param>
public sealed record TrayInputs(
    bool AntivirusLost,
    bool RealTimeEnabled,
    RealTimeState RealTimeState,
    bool RealTimePaused,
    EngineState Engine,
    bool HasSignatures);

public static class TrayStatus
{
    /// <summary>
    /// Rojo: el antivirus del sistema se apagó, el tiempo real falló o el motor dio error (lo que deja al equipo con
    /// menos protección de la esperada). Ámbar: algo apagado a propósito o pendiente (tiempo real apagado o en pausa,
    /// arrancando, sin firmas o sin ClamAV). Azul: todo en orden. El motor en espera es normal (se arranca al usarlo).
    /// </summary>
    public static TrayLevel Compute(TrayInputs i)
    {
        ArgumentNullException.ThrowIfNull(i);
        if (i.AntivirusLost || i.Engine == EngineState.Error || (i.RealTimeEnabled && i.RealTimeState == RealTimeState.Error))
            return TrayLevel.Error;
        if (i.Engine == EngineState.Missing || !i.HasSignatures)
            return TrayLevel.Warning;
        if (!i.RealTimeEnabled || i.RealTimePaused || i.RealTimeState != RealTimeState.Active)
            return TrayLevel.Warning;
        return TrayLevel.Ok;
    }

    public static string IconAsset(TrayLevel level) => level switch
    {
        TrayLevel.Error => "avares://ClamAVSentinel/Assets/tray-error.png",
        TrayLevel.Warning => "avares://ClamAVSentinel/Assets/tray-warning.png",
        _ => "avares://ClamAVSentinel/Assets/tray-ok.png",
    };

    public static string TooltipKey(TrayLevel level) => level switch
    {
        TrayLevel.Error => "TrayTipError",
        TrayLevel.Warning => "TrayTipWarning",
        _ => "TrayTipOk",
    };
}
