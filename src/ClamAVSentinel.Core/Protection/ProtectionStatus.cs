namespace ClamAVSentinel.Core.Protection;

/// <summary>Un antivirus registrado en el equipo (Defender o de terceros).</summary>
/// <param name="Name">Nombre que muestra el SO (p. ej. "Microsoft Defender Antivirus").</param>
/// <param name="Enabled">El producto está encendido.</param>
/// <param name="RealTimeEnabled">Su protección en tiempo real está activa (implica <paramref name="Enabled"/>).</param>
/// <param name="UpToDate">Firmas al día; null si el SO no lo informa.</param>
/// <param name="IsDefender">Es el antivirus integrado de Windows.</param>
public sealed record AntivirusProduct(
    string Name,
    bool Enabled,
    bool RealTimeEnabled,
    bool? UpToDate,
    bool IsDefender = false)
{
    /// <summary>Protege de verdad: encendido y con tiempo real.</summary>
    public bool IsProtecting => Enabled && RealTimeEnabled;
}

/// <summary>
/// Protección que ya tiene el equipo según el SO (spec 5.0). Inmutable; dos estados con los mismos datos son iguales
/// (el monitor lo usa para avisar solo cuando algo cambia).
/// </summary>
public sealed record ProtectionStatus
{
    /// <summary>Antivirus encontrados (puede estar vacía: ninguno, o no se pudo saber; ver <see cref="IsUnknown"/>).</summary>
    public IReadOnlyList<AntivirusProduct> Products { get; init; } = [];

    /// <summary>De dónde salió el dato, en texto técnico (p. ej. "SecurityCenter2 + MSFT_MpComputerStatus", "XProtect").</summary>
    public string Source { get; init; } = string.Empty;

    /// <summary>Motivo técnico si la consulta falló en parte o del todo.</summary>
    public string? Error { get; init; }

    /// <summary>
    /// La fuente principal (Centro de seguridad en Windows) no respondió: la lista puede estar incompleta. Es lo
    /// normal en Windows Server, donde SecurityCenter2 no existe.
    /// </summary>
    public bool IsUnknown { get; init; }

    /// <summary>Defender contestó por su propia WMI (MSFT_MpComputerStatus), aunque esté apagado.</summary>
    public bool DefenderResponded { get; init; }

    /// <summary>Algún antivirus protege con tiempo real.</summary>
    public bool IsProtected => Products.Any(p => p.IsProtecting);

    /// <summary>
    /// Hay datos suficientes para decir si el equipo está protegido o no. Si es false (no respondió nada), el
    /// monitor no lo toma como caída de la protección.
    /// </summary>
    public bool IsConclusive => !IsUnknown || Products.Count > 0;

    /// <summary>Estado "no se sabe": ninguna fuente dio datos.</summary>
    public static ProtectionStatus Unknown(string source, string? error = null) =>
        new() { Source = source, Error = error, IsUnknown = true };

    public bool Equals(ProtectionStatus? other) =>
        other is not null
        && Products.SequenceEqual(other.Products)
        && Source == other.Source
        && Error == other.Error
        && IsUnknown == other.IsUnknown
        && DefenderResponded == other.DefenderResponded;

    public override int GetHashCode() => HashCode.Combine(Products.Count, Source, Error, IsUnknown, DefenderResponded);
}

/// <summary>Consulta al SO qué antivirus tiene el equipo. Cada SO aporta la suya (Platform).</summary>
public interface IProtectionProbe
{
    /// <summary>
    /// Devuelve el estado actual. No debe lanzar por fallos del SO (los informa en <see cref="ProtectionStatus.Error"/>);
    /// solo lanza <see cref="OperationCanceledException"/> si se cancela.
    /// </summary>
    Task<ProtectionStatus> ProbeAsync(CancellationToken cancellationToken = default);
}
