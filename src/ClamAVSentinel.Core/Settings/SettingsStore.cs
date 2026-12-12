using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Paths;

namespace ClamAVSentinel.Core.Settings;

/// <summary>Error de tipo o de rango en una clave concreta al importar o cargar.</summary>
public sealed record SettingsKeyError(string Key, string Message);

/// <summary>Resultado de <see cref="SettingsStore.Import"/>. Si <see cref="FatalError"/> no es nulo no se cambió nada.</summary>
public sealed record ImportResult
{
    public IReadOnlyList<string> AppliedKeys { get; init; } = [];

    public IReadOnlyList<string> IgnoredKeys { get; init; } = [];

    public IReadOnlyList<SettingsKeyError> Errors { get; init; } = [];

    /// <summary>Mensajes para el usuario (ya traducidos) sobre claves ignoradas o versión más nueva.</summary>
    public IReadOnlyList<string> Warnings { get; init; } = [];

    public string? FatalError { get; init; }

    public bool Success => FatalError is null;
}

/// <summary>
/// Lee y guarda settings.json. Guardado atómico (temporal + reemplazo) para que un corte de luz no deje el archivo a
/// medias; un archivo dañado se conserva aparte en lugar de pisarlo con los valores por defecto.
/// </summary>
public sealed class SettingsStore
{
    private readonly Lock _gate = new();
    private readonly string _file;
    private AppSettings _current = AppSettings.Default;

    public SettingsStore(AppPaths paths)
        : this(paths.SettingsFile)
    {
    }

    public SettingsStore(string settingsFile)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(settingsFile);
        _file = Path.GetFullPath(settingsFile);
    }

    internal static JsonSerializerOptions JsonOptions { get; } = CreateOptions();

    public string FilePath => _file;

    public AppSettings Current
    {
        get
        {
            lock (_gate) return _current;
        }
    }

    /// <summary>Copia del archivo dañado de la última carga, si la hubo.</summary>
    public string? CorruptBackupPath { get; private set; }

    /// <summary>Claves inválidas encontradas en la última carga (se usaron los valores por defecto para ellas).</summary>
    public IReadOnlyList<SettingsKeyError> LoadErrors { get; private set; } = [];

    public event EventHandler<AppSettings>? Changed;

    /// <summary>
    /// Carga el archivo. Sin archivo → valores por defecto. JSON roto → se renombra a settings.json.corrupt-&lt;fecha&gt;
    /// y se usan los valores por defecto. Claves con tipo incorrecto → se conserva una copia y se ignoran solo ellas.
    /// </summary>
    public AppSettings Load()
    {
        lock (_gate)
        {
            CorruptBackupPath = null;
            LoadErrors = [];

            if (!File.Exists(_file))
                return _current = AppSettings.Default;

            JsonObject? root;
            try
            {
                root = ParseObject(File.ReadAllText(_file));
            }
            catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
            {
                root = null;
            }

            if (root is null)
            {
                CorruptBackupPath = PreserveCorrupt(move: true);
                return _current = AppSettings.Default;
            }

            var merge = Merge(AppSettings.Default, root);
            if (merge.Errors.Count > 0)
            {
                // Copia y no movimiento: el archivo sigue siendo legible, pero el próximo guardado perdería esos valores.
                CorruptBackupPath = PreserveCorrupt(move: false);
                LoadErrors = merge.Errors;
            }

            return _current = merge.Settings;
        }
    }

    /// <summary>Guarda y pasa a ser el valor actual.</summary>
    public void Save(AppSettings settings)
    {
        ArgumentNullException.ThrowIfNull(settings);
        settings = settings with { SchemaVersion = AppSettings.CurrentSchemaVersion };
        lock (_gate)
        {
            WriteAtomic(_file, JsonSerializer.Serialize(settings, JsonOptions));
            _current = settings;
        }

        Changed?.Invoke(this, settings);
    }

    /// <summary>Aplica un cambio sobre el valor actual y lo guarda.</summary>
    public AppSettings Update(Func<AppSettings, AppSettings> change)
    {
        ArgumentNullException.ThrowIfNull(change);
        AppSettings updated;
        lock (_gate) updated = change(_current);
        Save(updated);
        return updated;
    }

    /// <summary>Vuelve a los valores por defecto ("Borrar ajustes").</summary>
    public void Reset() => Save(AppSettings.Default);

    public void Export(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);
        WriteAtomic(Path.GetFullPath(path), JsonSerializer.Serialize(Current, JsonOptions));
    }

    /// <summary>
    /// Importa recorriendo las claves del archivo importado (no las del almacén actual: ese era el fallo de la
    /// versión Tauri, que tras "Borrar ajustes" no restauraba nada). Cada clave se valida por separado.
    /// </summary>
    public ImportResult Import(string path)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(path);

        JsonObject? root;
        try
        {
            root = ParseObject(File.ReadAllText(path));
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException or InvalidOperationException)
        {
            return new ImportResult { FatalError = Strings.Format("SettingsImportInvalidJson", ex.Message) };
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return new ImportResult { FatalError = Strings.Format("SettingsImportReadError", ex.Message) };
        }

        if (root is null)
            return new ImportResult { FatalError = Strings.Get("SettingsImportNotObject") };

        MergeResult merge;
        lock (_gate) merge = Merge(_current, root);

        if (merge.Applied.Count > 0)
            Save(merge.Settings);

        return new ImportResult
        {
            AppliedKeys = merge.Applied,
            IgnoredKeys = merge.Ignored,
            Errors = merge.Errors,
            Warnings = merge.Warnings,
        };
    }

    private sealed record MergeResult(
        AppSettings Settings,
        List<string> Applied,
        List<string> Ignored,
        List<SettingsKeyError> Errors,
        List<string> Warnings);

    /// <summary>
    /// Superpone las claves de <paramref name="source"/> sobre <paramref name="baseline"/>, una a una, para que una
    /// clave mala no impida aplicar las demás.
    /// </summary>
    private static MergeResult Merge(AppSettings baseline, JsonObject source)
    {
        var known = JsonOptions.GetTypeInfo(typeof(AppSettings)).Properties
            .Select(p => p.Name)
            .ToDictionary(n => n, n => n, StringComparer.OrdinalIgnoreCase);
        const string schemaKey = "schemaVersion";

        var merged = (JsonObject)JsonSerializer.SerializeToNode(baseline, JsonOptions)!;
        var applied = new List<string>();
        var ignored = new List<string>();
        var errors = new List<SettingsKeyError>();
        var warnings = new List<string>();

        foreach (var (rawKey, value) in source)
        {
            if (!known.TryGetValue(rawKey, out var key))
            {
                ignored.Add(rawKey);
                warnings.Add(Strings.Format("SettingsImportUnknownKey", rawKey));
                continue;
            }

            if (key == schemaKey)
            {
                // No se aplica: siempre se escribe la versión actual. Solo avisa si el archivo es más nuevo.
                if (value is JsonValue v && v.TryGetValue(out int version) && version > AppSettings.CurrentSchemaVersion)
                    warnings.Add(Strings.Format("SettingsImportNewerSchema", version.ToString(CultureInfo.InvariantCulture)));
                continue;
            }

            var candidate = (JsonObject)merged.DeepClone();
            candidate[key] = value?.DeepClone();
            AppSettings? parsed;
            try
            {
                parsed = candidate.Deserialize<AppSettings>(JsonOptions);
            }
            catch (JsonException)
            {
                parsed = null;
            }

            if (parsed is null || parsed.InvalidKeys().Contains(key))
            {
                errors.Add(new SettingsKeyError(key, Strings.Format("SettingsImportInvalidValue", key)));
                continue;
            }

            merged = candidate;
            applied.Add(key);
        }

        var settings = merged.Deserialize<AppSettings>(JsonOptions)! with { SchemaVersion = AppSettings.CurrentSchemaVersion };
        return new MergeResult(settings, applied, ignored, errors, warnings);
    }

    private static JsonObject? ParseObject(string json) =>
        JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { AllowTrailingCommas = true }) as JsonObject;

    /// <summary>Conserva el archivo dañado con un nombre único para que el usuario pueda recuperarlo.</summary>
    private string PreserveCorrupt(bool move)
    {
        var stamp = DateTime.Now.ToString("yyyyMMdd-HHmmss", CultureInfo.InvariantCulture);
        var target = $"{_file}.corrupt-{stamp}";
        for (var i = 1; File.Exists(target); i++)
            target = $"{_file}.corrupt-{stamp}-{i}";

        if (move)
            File.Move(_file, target);
        else
            File.Copy(_file, target);
        return target;
    }

    /// <summary>Escribe en un temporal de la misma carpeta (mismo volumen) y lo mueve encima del destino.</summary>
    internal static void WriteAtomic(string path, string content)
    {
        var dir = Path.GetDirectoryName(path)!;
        Directory.CreateDirectory(dir);
        var temp = Path.Combine(dir, $".{Path.GetFileName(path)}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(temp, FileMode.CreateNew, FileAccess.Write, FileShare.None))
            using (var writer = new StreamWriter(stream))
            {
                writer.Write(content);
                writer.Flush();
                // Forzar a disco antes del reemplazo; si no, un corte podría dejar el archivo nuevo vacío.
                stream.Flush(flushToDisk: true);
            }

            File.Move(temp, path, overwrite: true);
        }
        catch
        {
            TryDelete(temp);
            throw;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // Un temporal huérfano no es grave; el error original es el que importa.
        }
    }

    private static JsonSerializerOptions CreateOptions()
    {
        var options = new JsonSerializerOptions(JsonSerializerDefaults.Web)
        {
            WriteIndented = true,
            // Un null en una clave no anulable (p. ej. exclusions) es un error de tipo, no un valor válido.
            RespectNullableAnnotations = true,
            NumberHandling = JsonNumberHandling.Strict,
        };
        options.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false));
        options.MakeReadOnly(populateMissingResolver: true);
        return options;
    }
}
