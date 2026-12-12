using System.Text.Json;
using System.Text.Json.Serialization;

namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>Lo que se guarda en clamd.instance.json para poder reutilizar nuestro clamd tras reiniciar la app.</summary>
public sealed record ClamdInstanceRecord(int Pid, ClamdEndpoint Endpoint, string ClamdPath, DateTimeOffset StartedAt);

/// <summary>
/// Decide si el clamd registrado es de verdad el nuestro (implementado por SO en Platform).
/// Si no lo es, no se le habla: cualquiera podría estar escuchando en ese puerto o socket.
/// </summary>
public interface IClamdOwnershipVerifier
{
    /// <param name="instance">Registro guardado.</param>
    /// <param name="expectedClamdPath">Ruta absoluta de nuestro clamd.</param>
    /// <param name="privateDirectory">Carpeta privada donde debe estar el socket Unix.</param>
    bool IsTrusted(ClamdInstanceRecord instance, string expectedClamdPath, string privateDirectory);
}

/// <summary>Lectura/escritura de clamd.instance.json.</summary>
internal static class ClamdInstanceFile
{
    public static ClamdInstanceRecord? TryRead(string path)
    {
        try
        {
            if (!File.Exists(path))
            {
                return null;
            }
            var dto = JsonSerializer.Deserialize(File.ReadAllText(path), ClamdJsonContext.Default.ClamdInstanceDto);
            if (dto is null || dto.Pid <= 0 || string.IsNullOrEmpty(dto.ClamdPath))
            {
                return null;
            }
            ClamdEndpoint endpoint;
            if (dto.TcpPort is int port and > 0 and <= 65535)
            {
                endpoint = ClamdEndpoint.Tcp(port);
            }
            else if (!string.IsNullOrEmpty(dto.SocketPath))
            {
                endpoint = ClamdEndpoint.UnixSocket(dto.SocketPath);
            }
            else
            {
                return null;
            }
            return new ClamdInstanceRecord(dto.Pid, endpoint, dto.ClamdPath, dto.StartedAt);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            // Archivo dañado o ilegible: se trata como si no hubiera instancia.
            return null;
        }
    }

    public static void Write(string path, ClamdInstanceRecord record)
    {
        var dto = new ClamdInstanceDto
        {
            Pid = record.Pid,
            TcpPort = (record.Endpoint as TcpClamdEndpoint)?.Port,
            SocketPath = (record.Endpoint as UnixSocketClamdEndpoint)?.Path,
            ClamdPath = record.ClamdPath,
            StartedAt = record.StartedAt,
        };
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, JsonSerializer.Serialize(dto, ClamdJsonContext.Default.ClamdInstanceDto));
        File.Move(tmp, path, overwrite: true);
    }

    public static void Delete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}

internal sealed class ClamdInstanceDto
{
    public int Pid { get; set; }
    public int? TcpPort { get; set; }
    public string? SocketPath { get; set; }
    public string ClamdPath { get; set; } = string.Empty;
    public DateTimeOffset StartedAt { get; set; }
}

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, WriteIndented = true)]
[JsonSerializable(typeof(ClamdInstanceDto))]
internal sealed partial class ClamdJsonContext : JsonSerializerContext;
