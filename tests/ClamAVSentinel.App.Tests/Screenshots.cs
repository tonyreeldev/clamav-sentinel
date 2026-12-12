using Avalonia;
using Avalonia.Headless;
using Avalonia.Media.Imaging;
using Avalonia.Styling;
using Avalonia.Threading;
using ClamAVSentinel.App.Views;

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

        await HeadlessApp.Session.Dispatch(() =>
        {
            foreach (var theme in new[] { ThemeVariant.Light, ThemeVariant.Dark })
            foreach (var (w, h) in new[] { (1120, 720), (900, 620) })
            foreach (var page in new[] { 0, 1, 2, 3 })
            {
                Application.Current!.RequestedThemeVariant = theme;
                var vm = App.CreateMainViewModel();
                vm.CurrentPage = vm.Pages[page];
                var window = new MainWindow { DataContext = vm, Width = w, Height = h };
                window.Show();
                Dispatcher.UIThread.RunJobs();
                using var frame = window.CaptureRenderedFrame();
                frame?.Save(Path.Combine(dir, $"{theme}-{w}x{h}-p{page}.png"), new PngBitmapEncoderOptions());
                window.Close();
            }
        }, CancellationToken.None);
    }
}
