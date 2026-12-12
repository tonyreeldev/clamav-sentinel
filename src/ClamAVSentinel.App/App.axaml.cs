using Avalonia;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.App.Views;

namespace ClamAVSentinel.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
            desktop.MainWindow = new MainWindow { DataContext = CreateMainViewModel() };
        base.OnFrameworkInitializationCompleted();
    }

    internal static MainWindowViewModel CreateMainViewModel() =>
        new([new DashboardViewModel(), new ScanViewModel(), new QuarantineViewModel(), new HistoryViewModel()]);
}
