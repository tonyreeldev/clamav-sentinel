namespace ClamAVSentinel.Core.Engine;

/// <summary>De dónde salió la instalación: carpeta conocida o, como último recurso, el PATH (se informa al usuario).</summary>
public enum ClamAvSource
{
    KnownLocation,
    Path,
}

/// <summary>Rutas absolutas de los binarios de ClamAV encontrados.</summary>
public sealed record ClamAvInstallation(string ClamscanPath, string? ClamdPath, string? FreshclamPath, ClamAvSource Source);

public interface IClamAvLocator
{
    /// <summary>Busca ClamAV; null si no está clamscan.</summary>
    ClamAvInstallation? Locate();
}
