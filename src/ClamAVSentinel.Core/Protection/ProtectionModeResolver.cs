using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Protection;

/// <summary>Modo con el que trabaja la app de verdad (spec 5.0).</summary>
public enum EffectiveProtectionMode
{
    /// <summary>Hay un antivirus activo: segunda opinión, vigilancia acotada y alerta si se apaga.</summary>
    Complement,

    /// <summary>No hay antivirus activo (o macOS): protección básica principal.</summary>
    Suite,
}

/// <summary>Por qué se eligió el modo; cada valor tiene su texto en Strings (clave = "ProtectionReason" + nombre).</summary>
public enum ProtectionModeReason
{
    /// <summary>El usuario forzó complemento en ajustes.</summary>
    ForcedComplement,

    /// <summary>El usuario forzó suite en ajustes.</summary>
    ForcedSuite,

    /// <summary>macOS no tiene antivirus completo del sistema (XProtect es básico).</summary>
    MacOS,

    /// <summary>Un antivirus está activo con tiempo real.</summary>
    ActiveAntivirus,

    /// <summary>Hay antivirus registrados pero ninguno con tiempo real activo, o no hay ninguno.</summary>
    NoActiveAntivirus,

    /// <summary>No se pudo consultar al SO; por precaución, suite.</summary>
    DetectionFailed,
}

/// <summary>Resultado del resolver: modo, motivo y, si aplica, el antivirus que lo decidió.</summary>
public sealed record ProtectionModeDecision(EffectiveProtectionMode Mode, ProtectionModeReason Reason, string? ProductName = null)
{
    /// <summary>
    /// Suite por un motivo firme (sin antivirus activo, macOS o elegido a mano): solo entonces se proponen los valores
    /// de suite. Un sondeo que no respondió (<see cref="ProtectionModeReason.DetectionFailed"/>) también da suite por
    /// precaución, pero no debe cambiar los ajustes del usuario.
    /// </summary>
    public bool OffersSuiteDefaults => Mode == EffectiveProtectionMode.Suite && Reason != ProtectionModeReason.DetectionFailed;

    /// <summary>Texto para el usuario en el idioma de la interfaz.</summary>
    public string Describe() => Reason == ProtectionModeReason.ActiveAntivirus
        ? Strings.Format("ProtectionReason" + Reason, ProductName ?? string.Empty)
        : Strings.Get("ProtectionReason" + Reason);
}

/// <summary>Función pura: ajuste del usuario + estado detectado → modo efectivo.</summary>
public static class ProtectionModeResolver
{
    /// <summary>
    /// Reglas (spec 5.0 y riesgos del plan de la etapa 2):
    /// <list type="number">
    /// <item>Complemento o suite forzados en ajustes se respetan siempre, también en macOS.</item>
    /// <item>Auto en macOS → suite.</item>
    /// <item>Auto con algún antivirus encendido y con tiempo real → complemento.</item>
    /// <item>Auto sin datos (ni Centro de seguridad ni Defender respondieron) → suite por precaución.</item>
    /// <item>Auto en el resto (ninguno activo; incluye Windows Server con Defender respondiendo pero apagado) → suite.</item>
    /// </list>
    /// En Windows Server el Centro de seguridad no existe (<see cref="ProtectionStatus.IsUnknown"/>), pero Defender
    /// responde por su WMI y aparece en la lista: si está activo, la regla 3 lo deja en complemento.
    /// </summary>
    public static ProtectionModeDecision Resolve(ProtectionModeSetting setting, ProtectionStatus status, bool isMacOS)
    {
        ArgumentNullException.ThrowIfNull(status);
        switch (setting)
        {
            case ProtectionModeSetting.Complement:
                return new(EffectiveProtectionMode.Complement, ProtectionModeReason.ForcedComplement);
            case ProtectionModeSetting.Suite:
                return new(EffectiveProtectionMode.Suite, ProtectionModeReason.ForcedSuite);
        }

        if (isMacOS)
            return new(EffectiveProtectionMode.Suite, ProtectionModeReason.MacOS);

        // Si hay varios, se nombra primero uno de terceros (Defender suele quedar pasivo junto a otro antivirus).
        var active = status.Products.Where(p => p.IsProtecting).OrderBy(p => p.IsDefender).FirstOrDefault();
        if (active is not null)
            return new(EffectiveProtectionMode.Complement, ProtectionModeReason.ActiveAntivirus, active.Name);

        if (!status.IsConclusive)
            return new(EffectiveProtectionMode.Suite, ProtectionModeReason.DetectionFailed);

        return new(EffectiveProtectionMode.Suite, ProtectionModeReason.NoActiveAntivirus);
    }
}
