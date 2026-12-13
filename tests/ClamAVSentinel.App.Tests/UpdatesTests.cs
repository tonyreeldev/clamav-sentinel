using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.Engine.Signatures;
using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Notifications;
using ClamAVSentinel.Core.Updates;

namespace ClamAVSentinel.App.Tests;

public class SignatureAutoUpdaterTests
{
    private DateTimeOffset _now = new(2026, 12, 12, 21, 0, 0, TimeSpan.FromHours(-5));

    [Fact]
    public async Task ActualizaCadaIntervalo_YAvisaTrasTresFallos()
    {
        using var settings = new TempSettings();
        var runs = 0;
        UpdateResult next = new UpdateResult.UpToDate();
        var notes = new List<AppNotification>();
        using var updater = new SignatureAutoUpdater(settings.Store, null, () => { runs++; return Task.FromResult<UpdateResult?>(next); },
            () => true, notes.Add, () => _now);

        await updater.TickAsync();
        await updater.TickAsync();
        Assert.Equal(1, runs); // no vuelve a bajar antes de 4 h

        next = new UpdateResult.Failed("sin red", null);
        for (var i = 0; i < 3; i++)
        {
            _now = _now.AddHours(i == 0 ? 4 : 1); // tras un fallo reintenta a la hora
            await updater.TickAsync();
        }
        Assert.Equal(4, runs);
        Assert.Equal(3, updater.ConsecutiveFailures);
        Assert.Single(notes);

        _now = _now.AddHours(1);
        await updater.TickAsync();
        Assert.Single(notes); // un solo aviso por racha

        next = new UpdateResult.Updated();
        _now = _now.AddHours(1);
        await updater.TickAsync();
        Assert.Equal(0, updater.ConsecutiveFailures);
    }

    [Fact]
    public async Task Desactivado_OSinPoder_NoHaceNada()
    {
        using var settings = new TempSettings(s => s with { AutoUpdateSignatures = false });
        var runs = 0;
        var canRun = true;
        using var updater = new SignatureAutoUpdater(settings.Store, null, () => { runs++; return Task.FromResult<UpdateResult?>(null); },
            () => canRun, _ => { }, () => _now);
        await updater.TickAsync();
        settings.Store.Update(s => s with { AutoUpdateSignatures = true });
        canRun = false;
        await updater.TickAsync();
        Assert.Equal(0, runs);
    }

    [Fact]
    public async Task ElUltimoIntento_SaleDelHistorial()
    {
        using var settings = new TempSettings();
        var dir = Path.Combine(Path.GetTempPath(), "cs-hist-" + Guid.NewGuid().ToString("N"));
        try
        {
            var history = new HistoryStore(dir);
            history.Append(new HistoryEntry { Kind = HistoryKind.SignatureUpdate, Status = HistoryStatus.Success, Timestamp = _now.AddHours(-1) });
            var runs = 0;
            using var updater = new SignatureAutoUpdater(settings.Store, history, () => { runs++; return Task.FromResult<UpdateResult?>(new UpdateResult.UpToDate()); },
                () => true, _ => { }, () => _now);
            await updater.TickAsync();
            Assert.Equal(0, runs);
            _now = _now.AddHours(3);
            await updater.TickAsync();
            Assert.Equal(1, runs);
        }
        finally
        {
            Directory.Delete(dir, true);
        }
    }
}

public class AppUpdateViewModelTests
{
    private static readonly AppRelease Release = new("9.0.0", "https://github.com/tonyreeldev/clamav-sentinel/releases/tag/v9.0.0",
        "https://github.com/x/setup.exe", "ClamAVSentinel-9.0.0-setup-x64.exe", "https://github.com/x/setup.exe.sha256");

    [Fact]
    public async Task HayVersion_AvisaUnaVez_EInstala()
    {
        using var settings = new TempSettings();
        var notes = new List<AppNotification>();
        string? installed = null;
        var vm = new AppUpdateViewModel(_ => Task.FromResult<AppRelease?>(Release), (_, _) => Task.FromResult(@"C:\tmp\setup.exe"), settings.Store)
        {
            Notify = notes.Add,
            Install = p => { installed = p; return Task.CompletedTask; },
        };
        await vm.CheckAsync(manual: false);
        await vm.CheckAsync(manual: false);
        Assert.True(vm.IsAvailable);
        Assert.True(vm.CanInstall);
        Assert.Single(notes);

        await vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal(@"C:\tmp\setup.exe", installed);
    }

    [Fact]
    public async Task SinSuma_AbreLaPagina()
    {
        string? opened = null;
        var vm = new AppUpdateViewModel(_ => Task.FromResult<AppRelease?>(Release with { ChecksumUrl = null }), (_, _) => Task.FromResult(""), null)
        {
            OpenUrl = u => opened = u,
            Install = _ => throw new InvalidOperationException("no debe instalar"),
        };
        await vm.CheckAsync(manual: true);
        Assert.False(vm.CanInstall);
        await vm.InstallUpdateCommand.ExecuteAsync(null);
        Assert.Equal(Release.PageUrl, opened);
    }

    [Fact]
    public async Task Manual_AlDia_YError()
    {
        var vm = new AppUpdateViewModel(_ => Task.FromResult<AppRelease?>(null), null, null);
        await vm.CheckAsync(manual: true);
        Assert.Contains(AppLinks.Version, vm.StatusText);

        var failing = new AppUpdateViewModel(_ => throw new HttpRequestException("sin red"), null, null);
        await failing.CheckAsync(manual: true);
        Assert.False(string.IsNullOrEmpty(failing.StatusText));
    }

    [Fact]
    public async Task Automatico_Desactivado_NoConsulta()
    {
        using var settings = new TempSettings(s => s with { CheckAppUpdates = false });
        var calls = 0;
        var vm = new AppUpdateViewModel(_ => { calls++; return Task.FromResult<AppRelease?>(null); }, null, settings.Store);
        await vm.CheckAsync(manual: false);
        Assert.Equal(0, calls);
        await vm.CheckAsync(manual: true);
        Assert.Equal(1, calls);
    }
}
