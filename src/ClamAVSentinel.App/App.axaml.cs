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
            // Al salir se apaga el clamd propio (si no, quedaría vivo ocupando memoria).
            desktop.Exit += (_, _) => services.Engine.DisposeAsync().AsTask().Wait(TimeSpan.FromSeconds(20));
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
        var scan = new ScanViewModel(services.Scans, services.Engine, services.Settings, services.Quarantine, dialogs);
        MainWindowViewModel? main = null;
        var dashboard = new DashboardViewModel(services.Engine, services.History, services.Quarantine, type =>
        {
            scan.Prepare(type);
            main?.NavigateTo<ScanViewModel>();
        });
        var quarantine = new QuarantineViewModel(services.Quarantine, services.History, dialogs);
        main = new MainWindowViewModel([dashboard, scan, quarantine, new HistoryViewModel(services.History, services.Paths.LogsDir, dialogs)]);
        void ShowEngine()
        {
            var e = services.Engine;
            (main.EngineStatusText, main.EngineStatusKind) = e.State switch
            {
                EngineState.Running => (Strings.Get("EngineRunning"), "ok"),
                EngineState.Starting => (Strings.Get("EngineStarting"), "warning"),
                EngineState.Missing => (Strings.Get("EngineMissing"), "error"),
                EngineState.Error => (Strings.Get("EngineError"), "error"),
                // En espera (se arranca al analizar) es lo normal; solo es aviso si faltan las firmas.
                _ => (Strings.Get("EngineStopped"), e.Signatures.HasSignatures ? "idle" : "warning"),
            };
            main.EngineVersion = e.ClamdVersion ?? "";
            var daily = e.Signatures.Get("daily") ?? e.Signatures.Get("main");
            main.SignaturesText = daily is null ? Strings.Get("SignaturesNone") : Strings.Format("SignaturesRevision", daily.Version);
        }
        services.Engine.Changed += (_, _) => Avalonia.Threading.Dispatcher.UIThread.Post(ShowEngine);
        ShowEngine();
        main.AdvancedMode = services.Settings.Current.AdvancedMode;
        main.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainWindowViewModel.AdvancedMode))
                services.Settings.Update(s => s with { AdvancedMode = main.AdvancedMode });
        };
        return main;
    }
}
