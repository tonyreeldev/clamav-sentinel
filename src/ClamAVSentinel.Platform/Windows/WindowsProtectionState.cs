using ClamAVSentinel.Core.Protection;

namespace ClamAVSentinel.Platform.Windows;

/// <summary><c>productState</c> de SecurityCenter2 ya decodificado.</summary>
/// <param name="Enabled">El producto está encendido (para el Centro de seguridad equivale a tiempo real activo).</param>
/// <param name="UpToDate">Firmas al día; null si el valor no es uno de los conocidos.</param>
internal readonly record struct DecodedProductState(bool Enabled, bool? UpToDate);

/// <summary>Fila de <c>AntiVirusProduct</c> tal como la da WMI.</summary>
internal sealed record SecurityCenterProduct(string Name, uint ProductState);

/// <summary>Lo que interesa de <c>MSFT_MpComputerStatus</c> (Defender).</summary>
/// <param name="SignatureAgeDays">AntivirusSignatureAge en días; null si no se informa (WMI usa uint.MaxValue).</param>
/// <param name="SignaturesOutOfDate">DefenderSignaturesOutOfDate (solo en Windows recientes).</param>
/// <param name="RunningMode">AMRunningMode: "Normal", "Passive Mode", "SxS Passive Mode", "EDR Block Mode"…</param>
internal sealed record DefenderComputerStatus(
    bool AntivirusEnabled,
    bool RealTimeProtectionEnabled,
    int? SignatureAgeDays,
    bool? SignaturesOutOfDate,
    string? RunningMode);

/// <summary>
/// Lógica pura de la sonda de Windows (sin WMI), separada para probarla en cualquier SO.
/// </summary>
internal static class WindowsProtectionState
{
    internal const string SecurityCenterSource = "SecurityCenter2";
    internal const string DefenderSource = "MSFT_MpComputerStatus";
    internal const string DefaultDefenderName = "Microsoft Defender Antivirus";

    /// <summary>Días sin actualizar a partir de los cuales Defender se da por desactualizado (su AVSignatureDue por defecto).</summary>
    internal const int DefenderMaxSignatureAgeDays = 7;

    /// <summary>
    /// Decodifica <c>productState</c> de <c>root\SecurityCenter2\AntiVirusProduct</c>. Microsoft no lo documenta;
    /// el formato conocido son tres bytes, 0xAABBCC:
    /// <list type="bullet">
    /// <item>AA (alto): tipo de proveedor de seguridad (0x04 antivirus, 0x06 antivirus + antispyware como Defender…).
    /// No se usa.</item>
    /// <item>BB (medio): estado. 0x10 encendido, 0x11 encendido y pospuesto ("snoozed") → activo; 0x00 apagado,
    /// 0x01 caducado (licencia vencida) → apagado. Cualquier otro valor se toma como apagado.</item>
    /// <item>CC (bajo): firmas. 0x00 al día, 0x10 desactualizadas; otro valor → desconocido.</item>
    /// </list>
    /// Ejemplos reales: 397568 = 0x061100 (Defender activo, al día), 393472 = 0x060100 (Defender apagado),
    /// 397584 = 0x061110 (activo, desactualizado), 266240 = 0x041000 (antivirus de terceros activo, al día).
    /// </summary>
    internal static DecodedProductState DecodeProductState(uint productState)
    {
        var state = (productState >> 8) & 0xFF;
        var signatures = productState & 0xFF;
        var enabled = state is 0x10 or 0x11;
        bool? upToDate = signatures switch
        {
            0x00 => true,
            0x10 => false,
            _ => null,
        };
        return new DecodedProductState(enabled, upToDate);
    }

    /// <summary>
    /// Nombre del antivirus de Microsoft («Windows Defender», «Microsoft Defender Antivirus»). No basta con que contenga
    /// «Defender»: «Bitdefender Antivirus» también lo contiene y no es Defender.
    /// </summary>
    internal static bool IsDefenderName(string name)
    {
        var n = name.Trim();
        return n.StartsWith("Windows Defender", StringComparison.OrdinalIgnoreCase)
            || n.StartsWith("Microsoft Defender", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>
    /// Une las dos fuentes. <paramref name="securityCenter"/> null = SecurityCenter2 no respondió (Windows Server o
    /// error); <paramref name="defender"/> null = la WMI de Defender no respondió (otro antivirus lo reemplazó,
    /// Defender desinstalado o error). Defender, si responde, manda sobre lo que diga el Centro de seguridad de él.
    /// </summary>
    internal static ProtectionStatus Combine(
        IReadOnlyList<SecurityCenterProduct>? securityCenter,
        string? securityCenterError,
        DefenderComputerStatus? defender,
        string? defenderError)
    {
        var errors = new[] { securityCenterError, defenderError }.Where(e => !string.IsNullOrEmpty(e)).ToList();
        var error = errors.Count > 0 ? string.Join(" | ", errors) : null;

        if (securityCenter is null && defender is null)
            return ProtectionStatus.Unknown($"{SecurityCenterSource} + {DefenderSource}", error);

        var products = new List<AntivirusProduct>();
        foreach (var p in securityCenter ?? [])
        {
            var decoded = DecodeProductState(p.ProductState);
            products.Add(new AntivirusProduct(p.Name, decoded.Enabled, decoded.Enabled, decoded.UpToDate, IsDefenderName(p.Name)));
        }

        if (defender is not null)
        {
            var index = products.FindIndex(p => p.IsDefender);
            var name = index >= 0 ? products[index].Name : DefaultDefenderName;
            var fromWmi = FromDefender(name, defender);
            if (index >= 0)
                products[index] = fromWmi;
            else if (securityCenter is null || fromWmi.Enabled)
                // Sin Centro de seguridad es el único dato; con él, solo se agrega si está encendido (si no, sobra).
                products.Add(fromWmi);
        }

        var sources = new List<string>();
        if (securityCenter is not null)
            sources.Add(SecurityCenterSource);
        if (defender is not null)
            sources.Add(DefenderSource);

        return new ProtectionStatus
        {
            Products = products,
            Source = string.Join(" + ", sources),
            Error = error,
            IsUnknown = securityCenter is null,
            DefenderResponded = defender is not null,
        };
    }

    /// <summary>
    /// Defender según su WMI. En modo pasivo (otro antivirus es el principal) o "EDR Block" no protege en tiempo
    /// real aunque AntivirusEnabled diga true, así que cuenta como apagado.
    /// </summary>
    internal static AntivirusProduct FromDefender(string name, DefenderComputerStatus status)
    {
        var passive = status.RunningMode is { } mode
            && (mode.Contains("Passive", StringComparison.OrdinalIgnoreCase) || mode.Contains("EDR", StringComparison.OrdinalIgnoreCase));
        var enabled = status.AntivirusEnabled && !passive;
        bool? upToDate = status.SignaturesOutOfDate is { } outOfDate
            ? !outOfDate
            : status.SignatureAgeDays is { } age ? age <= DefenderMaxSignatureAgeDays : null;
        return new AntivirusProduct(name, enabled, enabled && status.RealTimeProtectionEnabled, upToDate, IsDefender: true);
    }
}
