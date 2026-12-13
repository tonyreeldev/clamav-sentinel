using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.Views;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Quarantine;
using ClamAVSentinel.Core.Scanning;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.App.ViewModels;

namespace ClamAVSentinel.App.Tests;

public static class HeadlessApp
{
    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>()
            .UseSkia()
            .UseHeadless(new AvaloniaHeadlessPlatformOptions { UseHeadlessDrawing = false });

    private static readonly Lazy<HeadlessUnitTestSession> Lazy = new(() => HeadlessUnitTestSession.StartNew(typeof(HeadlessApp)));
    public static HeadlessUnitTestSession Session => Lazy.Value;
}

/// <summary>Diálogos que no muestran nada (capturas y pruebas).</summary>
public sealed class NullDialogs : IDialogs
{
    public Task<bool> ConfirmAsync(string title, string body, string confirmText, bool danger) => Task.FromResult(true);
    public Task<string?> SaveFileAsync(string suggestedName, string filterName, string extension) => Task.FromResult<string?>(null);
    public Task<IReadOnlyList<string>> PickFoldersAsync() => Task.FromResult<IReadOnlyList<string>>([]);
    public Task<IReadOnlyList<string>> PickFilesAsync() => Task.FromResult<IReadOnlyList<string>>([]);
}

/// <summary>
/// Capturas de la ventana en claro/oscuro y en varios anchos para revisar el diseño sin pantalla.
/// Solo corre con CLAMAVSENTINEL_SCREENSHOTS=&lt;carpeta&gt; (es lenta y escribe archivos).
/// </summary>
public class Screenshots
{
    [Fact]
    public async Task CaptureMainWindow()
    {
        var dir = Environment.GetEnvironmentVariable("CLAMAVSENTINEL_SCREENSHOTS");
        if (string.IsNullOrEmpty(dir))
            return;
        Directory.CreateDirectory(dir);

        // Datos de ejemplo en una carpeta temporal: nunca se tocan los datos reales del usuario.
        var root = Path.Combine(Path.GetTempPath(), "cs-shots-" + Guid.NewGuid().ToString("N"));
        var services = new AppServices(new AppPaths(root));
        var samples = Path.Combine(root, "muestras");
        Directory.CreateDirectory(samples);
        var files = new List<(string, string)>();
        foreach (var (name, sig) in new[] { ("setup_crack.exe", "Win.Trojan.Agent-98124"), ("pdf_bundle.msi", "PUA.Win.Adware.InstallCore"), ("factura_2026.scr", "Win.Dropper.Generic-4102") })
        {
            var p = Path.Combine(samples, name);
            await File.WriteAllTextAsync(p, new string('x', 4096) + name);
            files.Add((p, sig));
        }
        await services.Quarantine.QuarantineManyAsync(files);

        await HeadlessApp.Session.Dispatch(() =>
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var (w, h) in new[] { (1120, 720), (900, 620) })
            foreach (var page in new[] { 0, 1, 2, 3, 4, 5 })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var vm = App.CreateMainViewModel(services, new NullDialogs(), FakeProtection.WithDefender());
                vm.CurrentPage = vm.Pages[page];
                var window = new MainWindow { DataContext = vm, Width = w, Height = h };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-{w}x{h}-p{page}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
            // Pantallas de protección con datos de ejemplo: antivirus apagado (banner rojo) y el programador editando.
            services.Settings.Update(s => s with
            {
                Schedules =
                [
                    new ScheduledScanSettings { Type = ScanType.Quick, Frequency = ScheduleFrequency.Daily, Time = new TimeOnly(12, 30) },
                    new ScheduledScanSettings { Type = ScanType.Full, Frequency = ScheduleFrequency.Weekly, DayOfWeek = DayOfWeek.Friday, Time = new TimeOnly(21, 0), Action = ScheduledAction.ReportOnly },
                ],
            });
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var state in new[] { "lost", "editor" })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var fake = FakeProtection.WithDefender(on: state != "lost");
                fake.AntivirusLost = state == "lost";
                var vm = App.CreateMainViewModel(services, new NullDialogs(), fake);
                if (state == "editor")
                {
                    var scheduler = vm.Pages.OfType<SchedulerViewModel>().Single();
                    vm.CurrentPage = scheduler;
                    scheduler.Rows[1].EditCommand.Execute(null);
                }
                var window = new MainWindow { DataContext = vm, Width = 1120, Height = 900 };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-prot-{state}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
            // Modo avanzado: panel, programador y ajustes (con exclusiones de ejemplo).
            services.Settings.Update(s => s with { Exclusions = [@"D:\VMs", @"C:\Dev\**\node_modules", "*.vhdx"] });
            foreach (var page in new[] { 0, 4, 5 })
            {
                Application.Current!.RequestedThemeVariant = ThemeVariant.Light;
                var vm = App.CreateMainViewModel(services, new NullDialogs(), FakeProtection.WithDefender());
                vm.AdvancedMode = true;
                vm.Pages.OfType<DashboardViewModel>().First().AppUpdate!.Available = new ClamAVSentinel.Core.Updates.AppRelease(
                    "0.2.0", "https://github.com/tonyreeldev/clamav-sentinel/releases/tag/v0.2.0", "https://github.com/x", "x.exe", "https://github.com/x.sha256");
                vm.CurrentPage = vm.Pages[page];
                var window = new MainWindow { DataContext = vm, Width = 1120, Height = page == 5 ? 2300 : 1400 };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"Light-advanced-p{page}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
            // Bienvenida de la primera vez.
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var welcome = new WelcomeWindow();
                welcome.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = welcome.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-welcome.png"), new PngBitmapEncoderOptions());
                welcome.Close();
            }
            // Estados del análisis con datos de ejemplo (no hace falta ClamAV para revisar el diseño).
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var state in new[] { "running", "result" })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var vm = App.CreateMainViewModel(services, new NullDialogs(), FakeProtection.WithDefender());
                var scan = vm.Pages.OfType<ScanViewModel>().Single();
                vm.CurrentPage = scan;
                vm.AdvancedMode = true;
                scan.AddTargets([@"C:\Users\Demo\Downloads", @"D:\Proyectos\Builds"]);
                if (state == "running")
                {
                    scan.Phase = ScanPhase.Running;
                    scan.StartedText = "Iniciado 12/12/2026 05:44 · motor clamd";
                    scan.Percent = 64; scan.TotalUnknown = false; scan.PercentText = "64 % completado"; scan.RemainingText = "Restante: ~1m 42s";
                    scan.CurrentFile = @"C:\Users\Demo\Downloads\instaladores\docker-desktop-win-x64.exe";
                    scan.ScannedText = "28.412"; scan.SpeedText = "340 arch/s"; scan.Threats = 0;
                }
                else
                {
                    var r = new ScanResult
                    {
                        Id = Guid.NewGuid(), Request = ScanRequest.Quick(), State = ScanState.Completed, FilesScanned = 42180,
                        Skipped = 1, Errors = 0, StartedAt = DateTimeOffset.Now.AddMinutes(-3), FinishedAt = DateTimeOffset.Now,
                        Detections = [new(@"C:\Users\Demo\Downloads\setup_crack.exe", "Win.Trojan.Agent-98124", Severity.Malware),
                                      new(@"C:\Users\Demo\Downloads\pdf_bundle.msi", "PUA.Win.Adware.InstallCore", Severity.Pua)],
                        SkippedFiles = [new(@"C:\Users\Demo\Videos\backup.iso", "Supera el límite de 400 MB: no se analizó.")],
                    };
                    scan.Result = new ScanResultViewModel(r, null);
                    scan.Phase = ScanPhase.Finished;
                }
                var window = new MainWindow { DataContext = vm, Width = 1120, Height = 900 };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-scan-{state}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(root, true); } catch (IOException) { }
    }
}
