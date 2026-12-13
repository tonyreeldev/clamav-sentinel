using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.App.Tests;

/// <summary>Protección falsa para las pantallas (pruebas y capturas): solo guarda lo que le piden.</summary>
public sealed class FakeProtection : IProtectionControl
{
    public event EventHandler? Changed;

    public ProtectionStatus? Status { get; set; }
    public ProtectionModeDecision? Decision { get; set; }
    public bool AntivirusLost { get; set; }
    public RealTimeState RealTimeState { get; set; } = RealTimeState.Active;
    public DateTimeOffset? RealTimePausedUntil { get; set; }
    public string? RealTimeReason { get; set; }
    public IReadOnlyList<string> WatchedFolders { get; set; } = [];
    public IReadOnlyList<string> MissingFolders { get; set; } = [];
    public RealTimeCounters RealTimeCounters { get; set; } = new(0, 0, 0, 0, 0);
    public int RealTimeQueueLength { get; set; }
    public bool IsDevelopment { get; set; }
    public int Retries { get; private set; }
    public List<Guid> Started { get; } = [];
    public string? StartError { get; set; }

    public void PauseRealTime(TimeSpan duration) => RealTimePausedUntil = DateTimeOffset.Now + duration;
    public void ResumeRealTime() => RealTimePausedUntil = null;

    public Task RetryRealTimeAsync()
    {
        Retries++;
        return Task.CompletedTask;
    }

    public Task<string?> StartScheduledAsync(Guid id)
    {
        Started.Add(id);
        return Task.FromResult(StartError);
    }

    public void Raise() => Changed?.Invoke(this, EventArgs.Empty);

    /// <summary>Windows con Defender activo: complemento.</summary>
    public static FakeProtection WithDefender(bool on = true)
    {
        var defender = new AntivirusProduct("Microsoft Defender Antivirus", on, on, true, IsDefender: true);
        return new FakeProtection
        {
            Status = new ProtectionStatus { Products = [defender], Source = "prueba" },
            Decision = on
                ? new ProtectionModeDecision(EffectiveProtectionMode.Complement, ProtectionModeReason.ActiveAntivirus, defender.Name)
                : new ProtectionModeDecision(EffectiveProtectionMode.Suite, ProtectionModeReason.NoActiveAntivirus),
            WatchedFolders = [@"C:\Users\Demo\Downloads", @"C:\Users\Demo\Desktop"],
        };
    }
}

/// <summary>Ajustes en una carpeta temporal (nunca los del usuario).</summary>
public sealed class TempSettings : IDisposable
{
    private readonly string _dir = Path.Combine(Path.GetTempPath(), "cs-settings-" + Guid.NewGuid().ToString("N"));

    public TempSettings(Func<AppSettings, AppSettings>? initial = null)
    {
        Directory.CreateDirectory(_dir);
        Store = new SettingsStore(Path.Combine(_dir, "settings.json"));
        Store.Load();
        if (initial is not null)
            Store.Update(initial);
    }

    public SettingsStore Store { get; }

    public void Dispose()
    {
        try { Directory.Delete(_dir, true); } catch (IOException) { }
    }
}

/// <summary>Diálogos falsos: confirma lo que se diga y devuelve las carpetas indicadas.</summary>
public sealed class ScriptedDialogs(bool confirm = true, params string[] folders) : IDialogs
{
    public int Confirms { get; private set; }

    public Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger)
    {
        Confirms++;
        return Task.FromResult(confirm);
    }

    public Task<string?> SaveFileAsync(string suggestedName, string filterName, string extension) => Task.FromResult<string?>(null);
    public Task<IReadOnlyList<string>> PickFoldersAsync() => Task.FromResult<IReadOnlyList<string>>(folders);
    public Task<IReadOnlyList<string>> PickFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
}

public class ProtectionCardTests
{
    private static ProtectionCardViewModel Card(FakeProtection p, SettingsStore s, bool mac = false) => new(p, s, mac, a => a());

    [Fact]
    public void Complemento_ConDefender_MuestraModoAntivirusYCarpetas()
    {
        using var settings = new TempSettings();
        var card = Card(FakeProtection.WithDefender(), settings.Store);

        Assert.Equal(Strings.Get("ProtModeComplement"), card.ModeText);
        Assert.Equal("success", card.Kind);
        Assert.Contains("Microsoft Defender Antivirus", card.AntivirusText);
        Assert.Contains("Downloads", card.WatchingText);
        Assert.Contains("Desktop", card.WatchingText);
        Assert.Contains("Microsoft Defender Antivirus", card.LimitsText);
        Assert.DoesNotContain("100", card.LimitsText);
        Assert.True(card.ShowPause);
        Assert.False(card.ShowTurnOn);
        Assert.False(card.AntivirusLost);
    }

    [Fact]
    public void SinDecisionTodavia_DiceComprobando()
    {
        using var settings = new TempSettings();
        var card = Card(new FakeProtection(), settings.Store);
        Assert.Equal(Strings.Get("ProtChecking"), card.ModeText);
        Assert.Equal("info", card.Kind);
    }

    [Fact]
    public void AntivirusPerdido_BannerRojo()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender(on: false);
        p.AntivirusLost = true;
        var card = Card(p, settings.Store);

        Assert.True(card.AntivirusLost);
        Assert.Equal("error", card.Kind);
        Assert.Contains("Microsoft Defender Antivirus", card.LostText);
        Assert.Equal(Strings.Get("ProtModeSuite"), card.ModeText);
        Assert.Equal(Strings.Get("ProtLimitsSuite"), card.LimitsText);
    }

    [Fact]
    public void Apagar_Y_Activar_GuardanEnAjustes()
    {
        using var settings = new TempSettings();
        var card = Card(FakeProtection.WithDefender(), settings.Store);

        card.TurnOffCommand.Execute(null);
        Assert.False(settings.Store.Current.RealTime.Enabled);
        Assert.True(card.ShowTurnOn);
        Assert.False(card.ShowPause);
        Assert.Equal("warning", card.Kind);
        Assert.Equal("", card.WatchingText);

        card.TurnOnCommand.Execute(null);
        Assert.True(settings.Store.Current.RealTime.Enabled);
    }

    [Fact]
    public void Pausar_Y_Reanudar()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender();
        var card = Card(p, settings.Store);

        card.PauseCommand.Execute(null);
        Assert.NotNull(p.RealTimePausedUntil);
        Assert.True(card.ShowResume);
        Assert.False(card.ShowPause);
        Assert.Equal("warning", card.RealTimeKind);

        card.ResumeCommand.Execute(null);
        Assert.Null(p.RealTimePausedUntil);
        Assert.True(card.ShowPause);
    }

    [Fact]
    public async Task ErrorDelTiempoReal_MuestraMotivoYReintentar()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender();
        p.RealTimeState = RealTimeState.Error;
        p.RealTimeReason = "clamd no responde";
        var card = Card(p, settings.Store);

        Assert.Contains("clamd no responde", card.RealTimeText);
        Assert.True(card.ShowRetry);
        Assert.Equal("error", card.Kind);
        await card.RetryCommand.ExecuteAsync(null);
        Assert.Equal(1, p.Retries);
    }

    [Fact]
    public void Mac_MuestraXProtect()
    {
        Assert.Equal(Strings.Get("ProtAntivirusMac"), ProtectionCardViewModel.DescribeAntivirus(null, isMacOS: true));
        Assert.Equal(Strings.Get("ProtAntivirusNone"), ProtectionCardViewModel.DescribeAntivirus(new ProtectionStatus(), isMacOS: false));
    }

    [Fact]
    public void CambioDeEstado_SeRefleja()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender();
        var card = Card(p, settings.Store);
        p.AntivirusLost = true;
        p.Raise();
        Assert.True(card.AntivirusLost);
    }
}

public class SchedulerViewModelTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 12, 10, 10, 0, TimeSpan.Zero);

    private static SchedulerViewModel Vm(SettingsStore s, FakeProtection p, IDialogs? d = null) =>
        new(s, d ?? new ScriptedDialogs(), p.StartScheduledAsync, () => Now, TimeZoneInfo.Utc, a => a());

    [Fact]
    public void SinProgramados_MuestraVacio()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, new FakeProtection());
        Assert.True(vm.IsEmpty);
        Assert.Empty(vm.Rows);
    }

    [Fact]
    public void Nuevo_ProponeLaSiguienteMediaHora_YGuarda()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, new FakeProtection());

        vm.NewCommand.Execute(null);
        Assert.NotNull(vm.Editor);
        Assert.False(vm.IsEmpty);
        Assert.Equal(new TimeSpan(10, 30, 0), vm.Editor!.Time);
        vm.Editor.SetFrequencyCommand.Execute(ScheduleFrequency.Weekly);
        Assert.True(vm.Editor.IsWeekly);
        // Hoy es sábado: la lista empieza en lunes (índice 5 = sábado).
        Assert.Equal(5, vm.Editor.DayOfWeekIndex);
        vm.SaveCommand.Execute(null);

        Assert.Null(vm.Editor);
        var saved = Assert.Single(settings.Store.Current.Schedules);
        Assert.Equal(ScheduleFrequency.Weekly, saved.Frequency);
        Assert.Equal(DayOfWeek.Saturday, saved.DayOfWeek);
        Assert.Equal(new TimeOnly(10, 30), saved.Time);
        var row = Assert.Single(vm.Rows);
        Assert.Equal(Strings.Format("SchNext", Format.DateTime(new DateTimeOffset(2026, 12, 12, 10, 30, 0, TimeSpan.Zero))), row.NextText);
    }

    [Fact]
    public void Personalizado_SinCarpetas_NoGuarda()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, new FakeProtection());
        vm.NewCommand.Execute(null);
        vm.Editor!.SetTypeCommand.Execute(ScanType.Custom);
        vm.SaveCommand.Execute(null);

        Assert.NotNull(vm.Editor);
        Assert.Equal(Strings.Get("SchNeedFolders"), vm.Editor.Error);
        Assert.Empty(settings.Store.Current.Schedules);
    }

    [Fact]
    public async Task Personalizado_ConCarpetas_Guarda()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, new FakeProtection(), new ScriptedDialogs(true, @"D:\Proyectos", @"D:\Proyectos"));
        vm.NewCommand.Execute(null);
        vm.Editor!.SetTypeCommand.Execute(ScanType.Custom);
        await vm.Editor.AddFolderCommand.ExecuteAsync(null);
        vm.Editor.Quarantine = false;
        vm.SaveCommand.Execute(null);

        var saved = Assert.Single(settings.Store.Current.Schedules);
        Assert.Equal([@"D:\Proyectos"], saved.Paths);
        Assert.Equal(ScheduledAction.ReportOnly, saved.Action);
    }

    [Fact]
    public void Editar_ConservaElIdYCambiaLaHora()
    {
        var original = new ScheduledScanSettings { Type = ScanType.Full, Frequency = ScheduleFrequency.Monthly, DayOfMonth = 31 };
        using var settings = new TempSettings(s => s with { Schedules = [original] });
        var vm = Vm(settings.Store, new FakeProtection());

        vm.Rows[0].EditCommand.Execute(null);
        Assert.True(vm.Editor!.ShowMonthHint);
        vm.Editor.Time = new TimeSpan(22, 0, 0);
        vm.SaveCommand.Execute(null);

        var saved = Assert.Single(settings.Store.Current.Schedules);
        Assert.Equal(original.Id, saved.Id);
        Assert.Equal(new TimeOnly(22, 0), saved.Time);
        Assert.Equal(31, saved.DayOfMonth);
    }

    [Fact]
    public async Task Borrar_PideConfirmacion()
    {
        var a = new ScheduledScanSettings();
        using var settings = new TempSettings(s => s with { Schedules = [a] });
        var no = new ScriptedDialogs(confirm: false);
        var vm = Vm(settings.Store, new FakeProtection(), no);

        await vm.Rows[0].DeleteCommand.ExecuteAsync(null);
        Assert.Single(settings.Store.Current.Schedules);
        Assert.Equal(1, no.Confirms);

        var yes = Vm(settings.Store, new FakeProtection(), new ScriptedDialogs(confirm: true));
        await yes.Rows[0].DeleteCommand.ExecuteAsync(null);
        Assert.Empty(settings.Store.Current.Schedules);
        Assert.True(yes.IsEmpty);
    }

    [Fact]
    public void Desactivar_SinProximoInicio()
    {
        var a = new ScheduledScanSettings();
        using var settings = new TempSettings(s => s with { Schedules = [a] });
        var vm = Vm(settings.Store, new FakeProtection());

        vm.Rows[0].IsEnabled = false;
        Assert.False(settings.Store.Current.Schedules[0].Enabled);
        Assert.Equal(Strings.Get("SchNextNone"), vm.Rows[0].NextText);
    }

    [Fact]
    public async Task EjecutarAhora_VaAAnalisis_O_MuestraElError()
    {
        var a = new ScheduledScanSettings();
        using var settings = new TempSettings(s => s with { Schedules = [a] });
        var p = new FakeProtection();
        var vm = Vm(settings.Store, p);
        Type? went = null;
        vm.Navigate = t => went = t;

        await vm.Rows[0].RunNowCommand.ExecuteAsync(null);
        Assert.Equal([a.Id], p.Started);
        Assert.Equal(typeof(ScanViewModel), went);

        went = null;
        p.StartError = "Ya hay un análisis en curso.";
        await vm.Rows[0].RunNowCommand.ExecuteAsync(null);
        Assert.Null(went);
        Assert.Equal("Ya hay un análisis en curso.", vm.Message);
    }

    [Theory]
    [InlineData(DayOfWeek.Monday, 0)]
    [InlineData(DayOfWeek.Saturday, 5)]
    [InlineData(DayOfWeek.Sunday, 6)]
    public void DiasDeLaSemana_EmpiezanEnLunes(DayOfWeek day, int index)
    {
        Assert.Equal(index, ScheduleEditorViewModel.DayIndex(day));
        Assert.Equal(day, ScheduleEditorViewModel.DayFromIndex(index));
    }
}

public class ProtectionSettingsViewModelTests
{
    private static IReadOnlyList<string> ModeFolders(ProtectionModeSetting mode) =>
        mode == ProtectionModeSetting.Suite ? [@"C:\Descargas", @"C:\Escritorio", @"C:\Documentos"] : [@"C:\Descargas", @"C:\Escritorio"];

    private static ProtectionSettingsViewModel Vm(SettingsStore s, FakeProtection p, IDialogs? d = null) =>
        new(s, p, d ?? new ScriptedDialogs(), ModeFolders, a => a());

    [Fact]
    public void CargaLosAjustes()
    {
        using var settings = new TempSettings(s => s with { RealTime = s.RealTime with { Level = RealTimeLevel.Strict, ExtraFolders = [@"D:\Datos"] } });
        var vm = Vm(settings.Store, FakeProtection.WithDefender());

        Assert.Equal(ProtectionModeSetting.Auto, vm.Mode);
        Assert.Equal(RealTimeLevel.Strict, vm.SelectedLevel!.Level);
        Assert.True(vm.Levels.Single(l => l.Level == RealTimeLevel.Strict).IsSelected);
        Assert.Equal([@"C:\Descargas", @"C:\Escritorio", @"D:\Datos"], vm.Folders.Select(f => f.Path));
        Assert.Equal([false, false, true], vm.Folders.Select(f => f.CanRemove));
        Assert.Equal(Strings.Format("PModeNow", Strings.Get("ProtModeComplement")), vm.ModeNowText);
    }

    [Fact]
    public void TemaEIdioma_SeGuardanYAvisaQueElIdiomaPideReabrir()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, FakeProtection.WithDefender());
        Assert.Equal(AppTheme.System, vm.Theme);
        Assert.Equal(ProtectionSettingsViewModel.LanguageSystem, vm.LanguageKey);
        Assert.False(vm.LanguageRestartNeeded);

        vm.SetThemeCommand.Execute(AppTheme.Dark);
        Assert.Equal(AppTheme.Dark, settings.Store.Current.Theme);

        var other = Strings.Culture?.TwoLetterISOLanguageName == "en" || System.Globalization.CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "en" ? "es" : "en";
        vm.SetLanguageCommand.Execute(other);
        Assert.Equal(other, settings.Store.Current.Language);
        Assert.Equal(other, vm.LanguageKey);
        Assert.True(vm.LanguageRestartNeeded);

        vm.SetLanguageCommand.Execute(ProtectionSettingsViewModel.LanguageSystem);
        Assert.Equal("", settings.Store.Current.Language);
        Assert.False(vm.LanguageRestartNeeded);
    }

    [Fact]
    public void CadaCambio_SeGuardaAlMomento()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, FakeProtection.WithDefender());

        vm.SetModeCommand.Execute(ProtectionModeSetting.Suite);
        vm.SelectLevelCommand.Execute(vm.Levels.Single(l => l.Level == RealTimeLevel.Expert));
        vm.WatchUsb = false;
        vm.StartWithSystem = false;
        vm.CloseToTray = false;
        vm.ThreatsOnly = true;
        vm.RealTimeEnabled = false;

        var s = settings.Store.Current;
        Assert.Equal(ProtectionModeSetting.Suite, s.ProtectionMode);
        Assert.Equal(RealTimeLevel.Expert, s.RealTime.Level);
        Assert.False(s.RealTime.WatchRemovableDrives);
        Assert.False(s.StartWithSystem);
        Assert.False(s.CloseToTray);
        Assert.True(s.Notifications.ThreatsOnly);
        Assert.False(s.RealTime.Enabled);
    }

    [Fact]
    public async Task AnadirYQuitarCarpetas()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, FakeProtection.WithDefender(), new ScriptedDialogs(true, @"D:\Datos"));

        await vm.AddFolderCommand.ExecuteAsync(null);
        await vm.AddFolderCommand.ExecuteAsync(null);
        Assert.Equal([@"D:\Datos"], settings.Store.Current.RealTime.ExtraFolders);
        Assert.Equal(3, vm.Folders.Count);

        vm.Folders.Single(f => f.CanRemove).RemoveCommand.Execute(null);
        Assert.Empty(settings.Store.Current.RealTime.ExtraFolders);
        Assert.Equal(2, vm.Folders.Count);
    }

    [Fact]
    public void ModoSuite_MuestraSusCarpetas()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, FakeProtection.WithDefender(on: false));
        Assert.Equal(3, vm.Folders.Count(f => f.ByMode));
    }

    [Fact]
    public void CompilacionDeDesarrollo_SeAvisa()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender();
        p.IsDevelopment = true;
        Assert.True(Vm(settings.Store, p).IsDevelopment);
    }

    [Fact]
    public void TodosLosTextosNuevosExisten()
    {
        foreach (var key in new[] { "LevelSafe", "LevelBalanced", "LevelStrict", "LevelExpert" })
        {
            Assert.False(Strings.Get(key).StartsWith('['), key);
            Assert.False(Strings.Get(key + "Body").StartsWith('['), key + "Body");
            Assert.False(Strings.Get(key, new System.Globalization.CultureInfo("en")).StartsWith('['), key);
        }
    }
}

public class ExclusionsAndAdvancedTests
{
    private static ProtectionSettingsViewModel Vm(SettingsStore s, IDialogs? d = null) =>
        new(s, FakeProtection.WithDefender(), d ?? new ScriptedDialogs(), _ => [], a => a());

    [Fact]
    public async Task ExcluirCarpetaYArchivo_SeGuardaYSeQuita()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store, new ScriptedDialogs(true, @"D:\VMs"));

        await vm.AddExclusionFolderCommand.ExecuteAsync(null);
        Assert.Equal([@"D:\VMs"], settings.Store.Current.Exclusions);
        Assert.True(vm.HasExclusions);

        await vm.AddExclusionFolderCommand.ExecuteAsync(null);
        Assert.Equal(Strings.Get("PExclDuplicate"), vm.ExclusionError);
        Assert.Single(settings.Store.Current.Exclusions);

        vm.Exclusions[0].RemoveCommand.Execute(null);
        Assert.Empty(settings.Store.Current.Exclusions);
        Assert.False(vm.HasExclusions);
    }

    [Fact]
    public void Patron_Valido_SeAnade_Y_Vacio_SeRechaza()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store);

        vm.NewPattern = "  *.vhdx ";
        vm.AddPatternCommand.Execute(null);
        Assert.Equal(["*.vhdx"], settings.Store.Current.Exclusions);
        Assert.Equal("", vm.NewPattern);

        vm.NewPattern = "   ";
        vm.AddPatternCommand.Execute(null);
        Assert.NotEqual("", vm.ExclusionError);
        Assert.Single(settings.Store.Current.Exclusions);
    }

    [Fact]
    public void Patron_QueLoExcluyeTodo_SeRechaza()
    {
        using var settings = new TempSettings();
        var vm = Vm(settings.Store);
        vm.NewPattern = "**";
        vm.AddPatternCommand.Execute(null);
        Assert.Equal(Strings.Get(ClamAVSentinel.Core.Exclusions.ExclusionValidationErrors.MatchesEverything), vm.ExclusionError);
        Assert.Empty(settings.Store.Current.Exclusions);
    }

    [Fact]
    public void ArchivosTecnicos_ConRutasDeLaApp()
    {
        using var settings = new TempSettings();
        var paths = new ClamAVSentinel.Core.Paths.AppPaths(@"C:\Datos\ClamAVSentinel");
        string? opened = null;
        var vm = new ProtectionSettingsViewModel(settings.Store, FakeProtection.WithDefender(), new ScriptedDialogs(), _ => [], a => a())
        {
            Paths = paths,
            EngineFolder = () => @"C:\Apps\ClamAV Sentinel\clamav",
        };
        vm.OpenFolder = f => opened = f;


        Assert.Equal(6, vm.TechPaths.Count);
        Assert.Equal(paths.SettingsFile, vm.TechPaths[0].Path);
        vm.TechPaths[0].OpenCommand.Execute(null);
        Assert.Equal(paths.Root, opened);
        Assert.Equal(@"C:\Apps\ClamAV Sentinel\clamav", vm.TechPaths[^1].Path);
    }

    [Fact]
    public void TarjetaProteccion_DetallesAvanzados()
    {
        using var settings = new TempSettings();
        var p = FakeProtection.WithDefender();
        p.MissingFolders = [@"C:\NoExiste"];
        p.RealTimeCounters = new(12, 1, 3, 0, 0);
        p.RealTimeQueueLength = 2;
        var card = new ProtectionCardViewModel(p, settings.Store, false, a => a());

        Assert.Contains(@"C:\Users\Demo\Downloads", card.AdvancedText);
        Assert.Contains(@"C:\NoExiste", card.AdvancedText);
        Assert.Contains(Strings.Format("AdvRealTimeCounters", 12, 1, 3, 0, 2), card.AdvancedText);
        Assert.Contains("prueba", card.AdvancedText);
    }
}
