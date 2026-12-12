using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClamAVSentinel.Core.Protection;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Protección del equipo en Windows por WMI, sin PowerShell (spec 5.0):
/// <c>root\SecurityCenter2\AntiVirusProduct</c> (todos los antivirus registrados en el Centro de seguridad) y
/// <c>root\Microsoft\Windows\Defender\MSFT_MpComputerStatus</c> (detalle de Defender). En Windows Server no existe
/// SecurityCenter2: no es un error, el estado queda como "desconocido" con lo que diga Defender.
/// </summary>
[SupportedOSPlatform("windows")]
public sealed class WindowsProtectionProbe : IProtectionProbe
{
    private static readonly TimeSpan WmiTimeout = TimeSpan.FromSeconds(15);

    public Task<ProtectionStatus> ProbeAsync(CancellationToken cancellationToken = default) =>
        // WMI es síncrono y puede tardar unos segundos: fuera del hilo que llama.
        Task.Run(() => Probe(cancellationToken), cancellationToken);

    private static ProtectionStatus Probe(CancellationToken cancellationToken)
    {
        var (securityCenter, securityCenterError) = QuerySecurityCenter();
        cancellationToken.ThrowIfCancellationRequested();
        var (defender, defenderError) = QueryDefender();
        cancellationToken.ThrowIfCancellationRequested();
        return WindowsProtectionState.Combine(securityCenter, securityCenterError, defender, defenderError);
    }

    private static (IReadOnlyList<SecurityCenterProduct>? Products, string? Error) QuerySecurityCenter()
    {
        try
        {
            var products = new List<SecurityCenterProduct>();
            foreach (var mo in Query(@"root\SecurityCenter2", "SELECT displayName, productState FROM AntiVirusProduct"))
            {
                using (mo)
                {
                    var name = mo["displayName"] as string;
                    if (string.IsNullOrWhiteSpace(name) || mo["productState"] is not { } state)
                        continue;
                    products.Add(new SecurityCenterProduct(name.Trim(), Convert.ToUInt32(state, System.Globalization.CultureInfo.InvariantCulture)));
                }
            }
            return (products, null);
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.InvalidNamespace)
        {
            return (null, $"{WindowsProtectionState.SecurityCenterSource}: no disponible en este Windows (Server)");
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return (null, $"{WindowsProtectionState.SecurityCenterSource}: {ex.Message}");
        }
    }

    private static (DefenderComputerStatus? Status, string? Error) QueryDefender()
    {
        try
        {
            // SELECT * porque DefenderSignaturesOutOfDate no existe en Windows antiguos y nombrarlo haría fallar la consulta.
            foreach (var mo in Query(@"root\Microsoft\Windows\Defender", "SELECT * FROM MSFT_MpComputerStatus"))
            {
                using (mo)
                {
                    var age = Read(mo, "AntivirusSignatureAge") is { } a ? Convert.ToUInt32(a, System.Globalization.CultureInfo.InvariantCulture) : (uint?)null;
                    return (new DefenderComputerStatus(
                        Read(mo, "AntivirusEnabled") is true,
                        Read(mo, "RealTimeProtectionEnabled") is true,
                        age is null or > int.MaxValue ? null : (int)age.Value,
                        Read(mo, "DefenderSignaturesOutOfDate") as bool?,
                        Read(mo, "AMRunningMode") as string), null);
                }
            }
            return (null, $"{WindowsProtectionState.DefenderSource}: sin datos");
        }
        catch (ManagementException ex) when (ex.ErrorCode is ManagementStatus.InvalidNamespace or ManagementStatus.InvalidClass)
        {
            // Defender desinstalado o reemplazado: normal con antivirus de terceros en Server.
            return (null, null);
        }
        catch (Exception ex) when (ex is ManagementException or COMException or UnauthorizedAccessException)
        {
            return (null, $"{WindowsProtectionState.DefenderSource}: {ex.Message}");
        }
    }

    private static IEnumerable<ManagementBaseObject> Query(string scope, string query)
    {
        var options = new System.Management.EnumerationOptions { Timeout = WmiTimeout, ReturnImmediately = true, Rewindable = false };
        using var searcher = new ManagementObjectSearcher(new ManagementScope(scope), new ObjectQuery(query), options);
        using var results = searcher.Get();
        foreach (var mo in results)
            yield return mo;
    }

    /// <summary>Valor de la propiedad, o null si no existe en esta versión de Windows.</summary>
    private static object? Read(ManagementBaseObject mo, string property)
    {
        try
        {
            return mo[property];
        }
        catch (ManagementException ex) when (ex.ErrorCode == ManagementStatus.NotFound)
        {
            return null;
        }
    }
}
