using System.Text.Json.Nodes;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.Core.Tests;

public class ProtectionSettingsTests
{
    private const string V1File = """
        {
          "schemaVersion": 1,
          "theme": "dark",
          "language": "es",
          "exclusions": ["*.vhdx"],
          "autoQuarantine": false,
          "maxFileSizeMb": 300
        }
        """;

    [Fact]
    public void Load_V1File_KeepsValues_AndUsesDefaultsForNewKeys()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        File.WriteAllText(file, V1File);

        var s = new SettingsStore(file).Load();

        Assert.Equal(AppTheme.Dark, s.Theme);
        Assert.Equal(300, s.MaxFileSizeMb);
        Assert.Equal(["*.vhdx"], s.Exclusions);
        Assert.Equal(ProtectionModeSetting.Auto, s.ProtectionMode);
        Assert.True(s.RealTime.Enabled);
        Assert.Equal(RealTimeLevel.Balanced, s.RealTime.Level);
        Assert.Empty(s.Schedules);
        Assert.True(s.StartWithSystem);
        Assert.True(s.CloseToTray);
        Assert.True(s.Notifications.Enabled);
        Assert.False(s.SuiteDefaultsApplied);
        Assert.Equal(2, s.SchemaVersion);
    }

    [Fact]
    public void Save_V1File_WritesSchema2()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        File.WriteAllText(file, V1File);
        var store = new SettingsStore(file);
        store.Load();

        store.Update(s => s with { CloseToTray = false });

        var root = JsonNode.Parse(File.ReadAllText(file))!.AsObject();
        Assert.Equal(2, (int)root["schemaVersion"]!);
        Assert.False((bool)root["closeToTray"]!);
        Assert.Equal("auto", (string)root["protectionMode"]!);
    }

    [Fact]
    public void ExportImport_RoundTrips_NewKeys()
    {
        using var tmp = new TempDir();
        var a = new SettingsStore(tmp.File("a.json"));
        var custom = AppSettings.Default with
        {
            ProtectionMode = ProtectionModeSetting.Suite,
            RealTime = new RealTimeSettings { Enabled = false, Level = RealTimeLevel.Strict, ExtraFolders = [@"C:\Proyectos"], WatchRemovableDrives = false },
            Schedules =
            [
                new ScheduledScanSettings { Type = ScanType.Full, Frequency = ScheduleFrequency.Weekly, DayOfWeek = DayOfWeek.Friday, Time = new TimeOnly(21, 15) },
                new ScheduledScanSettings { Type = ScanType.Custom, Paths = [@"D:\Datos"], Frequency = ScheduleFrequency.Monthly, DayOfMonth = 31, Action = ScheduledAction.ReportOnly },
            ],
            StartWithSystem = false,
            CloseToTray = false,
            Notifications = new NotificationSettings { Enabled = true, ThreatsOnly = true },
            SuiteDefaultsApplied = true,
        };
        a.Save(custom);
        a.Export(tmp.File("export.json"));

        var b = new SettingsStore(tmp.File("b.json"));
        b.Load();
        var result = b.Import(tmp.File("export.json"));

        Assert.True(result.Success);
        Assert.Empty(result.Errors);
        Assert.Equal(custom, b.Current);
    }

    [Theory]
    [InlineData("""[{"id":"00000000-0000-0000-0000-000000000000","type":"quick"}]""")]
    [InlineData("""[{"type":"custom","paths":[]}]""")]
    [InlineData("""[{"type":"quick","dayOfMonth":32}]""")]
    [InlineData("""[{"type":"quick","frequency":"hourly"}]""")]
    [InlineData("""[{"type":"quick","time":"25:00"}]""")]
    [InlineData("""{"type":"quick"}""")]
    [InlineData("""[{"id":"11111111-1111-1111-1111-111111111111"},{"id":"11111111-1111-1111-1111-111111111111"}]""")]
    public void Import_InvalidSchedules_RejectsOnlyThatKey(string schedulesJson)
    {
        using var tmp = new TempDir();
        var import = tmp.File("import.json");
        File.WriteAllText(import, $$"""{ "theme": "light", "closeToTray": false, "schedules": {{schedulesJson}} }""");
        var store = new SettingsStore(tmp.File("settings.json"));
        store.Load();

        var result = store.Import(import);

        Assert.True(result.Success);
        Assert.Contains(result.Errors, e => e.Key == "schedules");
        Assert.Equal(AppTheme.Light, store.Current.Theme);
        Assert.False(store.Current.CloseToTray);
        Assert.Empty(store.Current.Schedules);
    }

    [Fact]
    public void Load_InvalidSchedules_KeepsTheRest()
    {
        using var tmp = new TempDir();
        var file = tmp.File("settings.json");
        File.WriteAllText(file, """{ "schemaVersion": 2, "theme": "dark", "schedules": [{"type":"quick","dayOfMonth":0}] }""");
        var store = new SettingsStore(file);

        var s = store.Load();

        Assert.Equal(AppTheme.Dark, s.Theme);
        Assert.Empty(s.Schedules);
        Assert.Contains(store.LoadErrors, e => e.Key == "schedules");
    }

    [Fact]
    public void ApplySuiteDefaults_OnlyOnce_AndKeepsExistingSchedules()
    {
        var first = ProtectionDefaults.ApplySuiteDefaults(AppSettings.Default, new TimeOnly(13, 0));
        Assert.True(first.AutoQuarantine);
        Assert.True(first.SuiteDefaultsApplied);
        var daily = Assert.Single(first.Schedules);
        Assert.Equal(ScanType.Quick, daily.Type);
        Assert.Equal(ScheduleFrequency.Daily, daily.Frequency);
        Assert.Equal(new TimeOnly(13, 0), daily.Time);

        // El usuario lo cambia después: no se vuelve a imponer.
        var changed = first with { AutoQuarantine = false, Schedules = [] };
        Assert.Same(changed, ProtectionDefaults.ApplySuiteDefaults(changed));

        var mine = new ScheduledScanSettings { Type = ScanType.Full, Frequency = ScheduleFrequency.Weekly };
        var withOwn = ProtectionDefaults.ApplySuiteDefaults(AppSettings.Default with { Schedules = [mine] });
        Assert.Equal([mine], withOwn.Schedules);
    }

    [Fact]
    public void Equality_ComparesListContents()
    {
        var a = AppSettings.Default with { RealTime = new RealTimeSettings { ExtraFolders = ["x"] } };
        var b = AppSettings.Default with { RealTime = new RealTimeSettings { ExtraFolders = ["x"] } };
        var c = AppSettings.Default with { RealTime = new RealTimeSettings { ExtraFolders = ["y"] } };
        Assert.Equal(a, b);
        Assert.NotEqual(a, c);
    }
}
