using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.App.Views;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            var services = AppServices.ForCurrentUser();
            ApplyLanguage(services.Settings.Current);
            ApplyTheme(services.Settings.Current.Theme);
            services.Settings.Changed += (_, s) => ApplyTheme(s.Theme);

            var window = new MainWindow();
            window.DataContext = CreateMainViewModel(services, new Dialogs(() => window));
            window.Attach(services.Settings);
            desktop.MainWindow = window;
        }
        base.OnFrameworkInitializationCompleted();
    }

    /// <summary>El idioma se fija antes de crear cualquier vista: los textos se leen al construirlas.</summary>
    public static void ApplyLanguage(AppSettings settings) =>
        Strings.Culture = LanguageResolver.ToCulture(LanguageResolver.Resolve(settings.Language));

    public static void ApplyTheme(AppTheme theme)
    {
        if (Current is null)
            return;
        // Default = sigue al sistema y cambia en vivo cuando el usuario cambia el tema del SO.
        Current.RequestedThemeVariant = theme switch
        {
            AppTheme.Light => ThemeVariant.Light,
            AppTheme.Dark => ThemeVariant.Dark,
            _ => ThemeVariant.Default,
        };
    }

    internal static MainWindowViewModel CreateMainViewModel(AppServices services, IDialogs dialogs)
    {
        var quarantine = new QuarantineViewModel(services.Quarantine, services.History, dialogs);
        var main = new MainWindowViewModel([new DashboardViewModel(), new ScanViewModel(), quarantine, new HistoryViewModel(services.History, services.Paths.LogsDir, dialogs)]);
        main.AdvancedMode = services.Settings.Current.AdvancedMode;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.AdvancedMode))
                services.Settings.Update(s => s with { AdvancedMode = main.AdvancedMode });
        };
        return main;
    }
}
