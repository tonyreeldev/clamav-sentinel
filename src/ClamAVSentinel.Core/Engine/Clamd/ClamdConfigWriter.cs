using System.Globalization;
using System.Text;

namespace ClamAVSentinel.Core.Engine.Clamd;

/// <summary>Parámetros del clamd.conf propio (los valores vienen de los ajustes y de las rutas de la app).</summary>
public sealed record ClamdConfigOptions(
    string DatabaseDirectory,
    ClamdEndpoint Endpoint,
    string LogFile,
    long MaxFileSizeBytes,
    long MaxScanSizeBytes)
{
    /// <summary>Conexiones en paralelo que abrirá el escáner (spec 4.3: por defecto 4).</summary>
    public int MaxConnections { get; init; } = 4;

    public int MaxThreads { get; init; } = 8;

    /// <summary>Segundos entre comprobaciones de firmas nuevas (recarga sin RELOAD forzado).</summary>
    public int SelfCheckSeconds { get; init; } = 600;

    /// <summary>Analizar dentro de comprimidos (ajuste ScanArchives).</summary>
    public bool ScanArchive { get; init; } = true;

    /// <summary>Detectar aplicaciones potencialmente no deseadas (ajuste DetectPua).</summary>
    public bool DetectPua { get; init; } = true;

    /// <summary>Alertas heurísticas (ajuste HeuristicAlerts).</summary>
    public bool HeuristicAlerts { get; init; } = true;
}

/// <summary>Genera el clamd.conf propio. Función pura: fácil de probar.</summary>
public static class ClamdConfigWriter
{
    // clamd no acepta límites de 4 GB o más (los guarda en 32 bits).
    private const long MaxLimitBytes = 4000L * 1024 * 1024;

    public static string Build(ClamdConfigOptions options)
    {
        ArgumentNullException.ThrowIfNull(options);
        ValidateLimit(options.MaxFileSizeBytes, nameof(options.MaxFileSizeBytes));
        ValidateLimit(options.MaxScanSizeBytes, nameof(options.MaxScanSizeBytes));
        ValidateValue(options.DatabaseDirectory, nameof(options.DatabaseDirectory));
        ValidateValue(options.LogFile, nameof(options.LogFile));

        var sb = new StringBuilder();
        sb.Append("# Generado por ClamAV Sentinel; se reescribe en cada arranque de clamd.\n");
        Line(sb, "DatabaseDirectory", options.DatabaseDirectory);

        switch (options.Endpoint)
        {
            case UnixSocketClamdEndpoint unix:
                ValidateValue(unix.Path, "LocalSocket");
                Line(sb, "LocalSocket", unix.Path);
                // Solo el usuario puede conectarse.
                Line(sb, "LocalSocketMode", "600");
                break;
            case TcpClamdEndpoint tcp:
                Line(sb, "TCPSocket", tcp.Port.ToString(CultureInfo.InvariantCulture));
                Line(sb, "TCPAddr", "127.0.0.1");
                break;
            default:
                throw new NotSupportedException($"Endpoint no soportado: {options.Endpoint}");
        }

        Line(sb, "LogFile", options.LogFile);
        Line(sb, "LogTime", "yes");
        Line(sb, "LogFileMaxSize", "10M");
        Line(sb, "LogRotate", "yes");
        Line(sb, "MaxFileSize", FormatSize(options.MaxFileSizeBytes));
        Line(sb, "MaxScanSize", FormatSize(options.MaxScanSizeBytes));
        // Lo que supera los límites se informa como Heuristics.Limits.Exceeded (nunca se da por limpio).
        Line(sb, "AlertExceedsMax", "yes");
        Line(sb, "ScanArchive", YesNo(options.ScanArchive));
        Line(sb, "DetectPUA", YesNo(options.DetectPua));
        Line(sb, "HeuristicAlerts", YesNo(options.HeuristicAlerts));
        Line(sb, "SelfCheck", options.SelfCheckSeconds.ToString(CultureInfo.InvariantCulture));
        // Sin fork: el PID que arrancamos es el de clamd y podemos vigilarlo.
        Line(sb, "Foreground", "yes");
        var threads = Math.Max(options.MaxThreads, options.MaxConnections + 1);
        Line(sb, "MaxThreads", threads.ToString(CultureInfo.InvariantCulture));
        return sb.ToString();
    }

    /// <summary>Escribe el archivo de forma atómica (temporal + reemplazo).</summary>
    public static void Write(string path, ClamdConfigOptions options)
    {
        var content = Build(options);
        var dir = Path.GetDirectoryName(Path.GetFullPath(path))!;
        Directory.CreateDirectory(dir);
        var tmp = path + ".tmp";
        File.WriteAllText(tmp, content, new UTF8Encoding(false));
        File.Move(tmp, path, overwrite: true);
    }

    internal static string FormatSize(long bytes)
    {
        const long mb = 1024 * 1024;
        return bytes % mb == 0
            ? (bytes / mb).ToString(CultureInfo.InvariantCulture) + "M"
            : bytes.ToString(CultureInfo.InvariantCulture);
    }

    private static string YesNo(bool value) => value ? "yes" : "no";

    private static void Line(StringBuilder sb, string key, string value) => sb.Append(key).Append(' ').Append(value).Append('\n');

    private static void ValidateLimit(long value, string name)
    {
        // 0 desactivaría el límite: no se permite, las ISO gigantes deben quedar como "omitidas por tamaño".
        ArgumentOutOfRangeException.ThrowIfLessThan(value, 1, name);
        ArgumentOutOfRangeException.ThrowIfGreaterThan(value, MaxLimitBytes, name);
    }

    private static void ValidateValue(string value, string name)
    {
        // El valor va hasta el fin de línea (clamd admite espacios sin comillas); un salto de línea inyectaría opciones.
        ArgumentException.ThrowIfNullOrWhiteSpace(value, name);
        if (value.AsSpan().IndexOfAny('\r', '\n', '\0') >= 0)
        {
            throw new ArgumentException($"{name} no puede contener saltos de línea.", name);
        }
    }
}
