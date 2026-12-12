using ClamAVSentinel.Core.Protection;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// macOS no tiene un antivirus completo del sistema: XProtect solo bloquea malware conocido al abrir apps y no
/// tiene tiempo real configurable (spec 5.0). Se informa como fuente, no como producto activo, y el modo Auto queda
/// en suite.
/// </summary>
public sealed class MacProtectionProbe : IProtectionProbe
{
    internal const string XProtectSource = "XProtect (macOS, básico)";

    public Task<ProtectionStatus> ProbeAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(new ProtectionStatus { Source = XProtectSource });
    }
}
