using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.Views;
using ClamAVSentinel.Core.Paths;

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
            foreach (var page in new[] { 0, 1, 2, 3 })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var vm = App.CreateMainViewModel(services, new NullDialogs());
                vm.CurrentPage = vm.Pages[page];
                var window = new MainWindow { DataContext = vm, Width = w, Height = h };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-{w}x{h}-p{page}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
        }, CancellationToken.None);
        try { Directory.Delete(root, true); } catch (IOException) { }
    }
}
