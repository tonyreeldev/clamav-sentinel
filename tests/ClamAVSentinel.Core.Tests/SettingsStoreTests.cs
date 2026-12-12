using System.Text.Json.Nodes;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests;

public class SettingsStoreTests
{
    private static AppSettings Customized() => AppSettings.Default with
    {
        Theme = AppTheme.Dark,
        Language = "en",
        Exclusions = [@"C:\Dev\**\node_modules", "*.vhdx"],
        ScanArchives = false,
        DetectPua = false,
        HeuristicAlerts = false,
        MaxFileSizeMb = 50,
        MaxScanSizeMb = 200,
        ScanConnections = 8,
        AutoQuarantine = true,
        AdvancedMode = true,
        WindowPlacement = new WindowPlacement { X = 10, Y = 20, Width = 1280, Height = 800, Maximized = true, ScreenName = "DISPLAY1" },
    };

    [Fact]
    public void Load_MissingFile_ReturnsDefaults()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));

        Assert.Equal(AppSettings.Default, store.Load());
        Assert.Null(store.CorruptBackupPath);
    }

    [Fact]
    public void SaveThenLoad_RoundTrips_WithSchemaVersionAndCamelCaseEnums()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        new SettingsStore(file).Save(Customized());

        var json = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(AppSettings.CurrentSchemaVersion, (int)json["schemaVersion"]!);
        Assert.Equal("dark", (string)json["theme"]!);
        Assert.True(json.ContainsKey("maxFileSizeMb"));

        Assert.Equal(Customized(), new SettingsStore(file).Load());
    }

    [Fact]
    public void Save_IsAtomic_LeavesNoTempFiles()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));

        store.Save(Customized());
        store.Save(AppSettings.Default);
        store.Export(tmp.File("export.json"));

        Assert.Equal(["export.json", "settings.json"], Directory.GetFiles(tmp.Path).Select(Path.GetFileName).Order());
    }

    [Fact]
    public void Load_CorruptFile_IsPreservedAndDefaultsUsed()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        const string broken = "{ \"theme\": \"dark\", ";
        File.WriteAllText(file, broken);

        var store = new SettingsStore(file);
        Assert.Equal(AppSettings.Default, store.Load());

        Assert.NotNull(store.CorruptBackupPath);
        Assert.StartsWith(file + ".corrupt-", store.CorruptBackupPath);
        Assert.Equal(broken, File.ReadAllText(store.CorruptBackupPath));
        Assert.False(File.Exists(file));
    }

    [Fact]
    public void Load_BadTypeInOneKey_KeepsOtherKeysAndBacksUp()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        File.WriteAllText(file, """{ "schemaVersion": 1, "theme": "dark", "maxFileSizeMb": "mucho" }""");

        var store = new SettingsStore(file);
        var loaded = store.Load();

        Assert.Equal(AppTheme.Dark, loaded.Theme);
        Assert.Equal(400, loaded.MaxFileSizeMb);
        Assert.Equal("maxFileSizeMb", Assert.Single(store.LoadErrors).Key);
        Assert.True(File.Exists(store.CorruptBackupPath));
        Assert.True(File.Exists(file));
    }

    [Fact]
    public void Import_AfterReset_RestoresEverything()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));
        store.Save(Customized());
        var export = tmp.File("backup.json");
        store.Export(export);

        store.Reset();
        Assert.Equal(AppSettings.Default, store.Current);

        var result = store.Import(export);

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Empty(result.IgnoredKeys);
        Assert.Equal(Customized(), store.Current);
        Assert.Equal(Customized(), new SettingsStore(tmp.File("settings.json")).Load());
        // Todas las claves de ajustes (20 desde la etapa 2, con welcomeShown); schemaVersion no se "aplica".
        Assert.Equal(20, result.AppliedKeys.Count);
    }

    [Fact]
    public void Import_UnknownKeys_AreIgnoredAndReported()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));
        var import = tmp.File("import.json");
        File.WriteAllText(import, """{ "Theme": "light", "colorAcento": "#00f", "tiempoReal": true }""");

        var result = store.Import(import);

        Assert.True(result.Success);
        Assert.Equal(["theme"], result.AppliedKeys);
        Assert.Equal(["colorAcento", "tiempoReal"], result.IgnoredKeys);
        Assert.Equal(2, result.Warnings.Count);
        Assert.Contains(result.Warnings, w => w.Contains("colorAcento", StringComparison.Ordinal));
        Assert.Equal(AppTheme.Light, store.Current.Theme);
    }

    [Fact]
    public void Import_TypeErrors_RejectOnlyThatKey()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));
        var import = tmp.File("import.json");
        File.WriteAllText(import, """
            { "theme": "violeta", "exclusions": null, "scanConnections": 0, "detectPua": "si", "language": "en" }
            """);

        var result = store.Import(import);

        Assert.True(result.Success);
        Assert.Equal(["language"], result.AppliedKeys);
        Assert.Equal(["theme", "exclusions", "scanConnections", "detectPua"], result.Errors.Select(e => e.Key));
        Assert.Equal(AppSettings.Default with { Language = "en" }, store.Current);
    }

    [Theory]
    [InlineData("{ \"theme\": \"dark\" ")]
    [InlineData("no es json")]
    [InlineData("[1, 2, 3]")]
    [InlineData("")]
    public void Import_BrokenJson_DoesNotTouchCurrentSettings(string content)
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        var store = new SettingsStore(file);
        store.Save(Customized());
        var before = File.ReadAllText(file);
        var import = tmp.File("import.json");
        File.WriteAllText(import, content);

        var result = store.Import(import);

        Assert.False(result.Success);
        Assert.NotNull(result.FatalError);
        Assert.Empty(result.AppliedKeys);
        Assert.Equal(Customized(), store.Current);
        Assert.Equal(before, File.ReadAllText(file));
    }

    [Fact]
    public void Import_NewerSchema_WarnsButImportsKnownKeys()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));
        var import = tmp.File("import.json");
        File.WriteAllText(import, """{ "schemaVersion": 7, "advancedMode": true }""");

        var result = store.Import(import);

        Assert.Single(result.Warnings);
        Assert.True(store.Current.AdvancedMode);
        Assert.Equal(AppSettings.CurrentSchemaVersion, store.Current.SchemaVersion);
    }

    [Fact]
    public void Reset_RestoresDefaults_AndRaisesChanged()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));
        store.Save(Customized());
        AppSettings? raised = null;
        store.Changed += (_, s) => raised = s;

        store.Reset();

        Assert.Equal(AppSettings.Default, store.Current);
        Assert.Equal(AppSettings.Default, raised);
        Assert.Equal(AppSettings.Default, new SettingsStore(tmp.File("settings.json")).Load());
    }

    [Fact]
    public void Update_AppliesChangeAndSaves()
    {
        using var tmp = new TempDir();
        var store = new SettingsStore(tmp.File("settings.json"));

        store.Update(s => s with { MaxScanSizeMb = 2048 });

        Assert.Equal(2048, new SettingsStore(tmp.File("settings.json")).Load().MaxScanSizeMb);
    }
}
