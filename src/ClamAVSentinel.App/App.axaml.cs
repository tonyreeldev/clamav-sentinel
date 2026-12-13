using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.ApplicationLifetimes;
using Avalonia.Markup.Xaml;
using Avalonia.Styling;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.App.Views;
using Avalonia.Threading;
using ClamAVSentinel.Core.Instance;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Settings;
using ClamAVSentinel.Platform;

namespace ClamAVSentinel.App;

public partial class App : Application
{
    public override void Initialize() => AvaloniaXamlLoader.Load(this);

    /// <summary>Instancia única ya adquirida por <see cref="Program"/> (null en pruebas y en el diseñador).</summary>
    internal static SingleInstance? Instance { get; set; }

    /// <summary>Arranque con <c>--background</c> (inicio con el sistema): solo bandeja, sin ventana.</summary>
    internal static bool StartInBackground { get; set; }

    private IClassicDesktopStyleApplicationLifetime? _desktop;
    private AppServices? _services;
    private ProtectionService? _protection;
    private TrayController? _tray;
    private MainWindow? _window;
    private MainWindowViewModel? _main;
    private bool _exiting;

    public override void OnFrameworkInitializationCompleted()
    {
        if (ApplicationLifetime is IClassicDesktopStyleApplicationLifetime desktop)
        {
            _desktop = desktop;
            // La app sigue en la bandeja con la ventana cerrada; solo "Salir" la termina.
            desktop.ShutdownMode = ShutdownMode.OnExplicitShutdown;

            var services = _services = AppServices.ForCurrentUser();
            ApplyLanguage(services.Settings.Current);
            ApplyTheme(services.Settings.Current.Theme);
            services.Settings.Changed += (_, s) => ApplyTheme(s.Theme);

            var notifier = PlatformDefaults.CreateNotifier(services.Engine.Runner);
            notifier.Activated += argument => Dispatcher.UIThread.Post(() => ShowWindow(argument));
            _protection = new ProtectionService(
                services,
                notifier,
                PlatformDefaults.CreateProtectionProbe(),
                PlatformDefaults.CreateStartupRegistration(),
                PlatformDefaults.CreateSchedulerBackend(services.Engine.Runner));

            var window = _window = new MainWindow();
            _main = CreateMainViewModel(services, new Dialogs(() => window), _protection);
            window.DataContext = _main;
            window.Attach(services.Settings);
            window.Closing += OnWindowClosing;

            _tray = new TrayController(_protection, () => ShowWindow(null), StartQuickScan, () => _ = ExitAsync());

            // Resultado de un análisis programado que corrió en esta instancia.
            services.Scans.Finished += (_, r) =>
            {
                if (r.Request.Scheduled && ScheduledScans.ResultNotification(r, services.Settings.Current.Notifications) is { } n)
                    _protection.Notify(n);
            };

            if (Instance is { } instance)
                instance.CommandReceived += command => Dispatcher.UIThread.Post(() => _ = OnInstanceCommandAsync(command));

            var settingsPage = _main.Pages.OfType<ProtectionSettingsViewModel>().First();
            settingsPage.OpenUrl = url => AppLinks.Open(window, url);
            settingsPage.OpenFolder = folder => AppLinks.OpenFolder(window, folder);
            settingsPage.ShowWelcome = ShowWelcomeAsync;
            if (settingsPage.AppUpdate is { } appUpdate)
            {
                appUpdate.OpenUrl = url => AppLinks.Open(window, url);
                appUpdate.Notify = n => _protection?.Notify(n);
                appUpdate.Install = async path =>
                {
                    AppUpdateService.RunInstaller(path);
                    await ExitAsync();
                };
                appUpdate.StartPeriodic(_backgroundStop.Token);
            }
            // Bienvenida de la primera vez: al abrirse la ventana (si arranca en la bandeja, cuando se abra).
            window.Opened += (_, _) =>
            {
                if (!services.Settings.Current.WelcomeShown)
                    Dispatcher.UIThread.Post(() => _ = ShowWelcomeAsync());
            };

            if (!StartInBackground)
                window.Show();
            _ = StartProtectionAsync();
        }
        base.OnFrameworkInitializationCompleted();
    }

    private bool _welcomeOpen;
    private SignatureAutoUpdater? _signatureUpdater;
    private readonly CancellationTokenSource _backgroundStop = new();

    private async Task ShowWelcomeAsync()
    {
        if (_window is null || _services is null || _welcomeOpen)
            return;
        _welcomeOpen = true;
        try
        {
            _services.Settings.Update(s => s with { WelcomeShown = true });
            await new WelcomeWindow().ShowDialog(_window);
        }
        finally
        {
            _welcomeOpen = false;
        }
    }

    private async Task StartProtectionAsync()
    {
        try
        {
            await _protection!.StartAsync();
            // Sin firmas no se detecta nada: la primera vez se descargan solas (unos 300 MB).
            if (_main?.Pages.OfType<DashboardViewModel>().FirstOrDefault() is { } dashboard)
            {
                await dashboard.EnsureSignaturesAsync();
                // Después, cada pocas horas y en silencio (también en la bandeja).
                _signatureUpdater = new SignatureAutoUpdater(_services!.Settings, _services.History,
                    dashboard.RunUpdateAsync, () => dashboard.CanRunUpdate, n => _protection?.Notify(n));
                _signatureUpdater.Start();
            }
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Protección: " + ex);
        }
    }

    private async Task OnInstanceCommandAsync(InstanceCommand command)
    {
        switch (command.Kind)
        {
            case InstanceCommandKind.ScanScheduled when command.Id is { } id:
                // Con la app abierta el análisis programado corre aquí y se ve en la pantalla Análisis.
                var error = await _protection!.StartScheduledAsync(id);
                if (error is not null)
                    System.Diagnostics.Trace.WriteLine("Programado: " + error);
                _main?.NavigateTo<ScanViewModel>();
                break;
            case InstanceCommandKind.Exit:
                await ExitAsync();
                break;
            default:
                ShowWindow(null);
                break;
        }
    }

    /// <summary>Muestra la ventana (desde la bandeja, otra instancia o una notificación) y va a la página pedida.</summary>
    private void ShowWindow(string? argument)
    {
        if (_window is null || _exiting)
            return;
        switch (argument)
        {
            case "page=quarantine":
                _main?.NavigateTo<QuarantineViewModel>();
                break;
            case "page=history":
                _main?.NavigateTo<HistoryViewModel>();
                break;
            case "page=scan":
                _main?.NavigateTo<ScanViewModel>();
                break;
        }
        if (!_window.IsVisible)
            _window.Show();
        if (_window.WindowState == WindowState.Minimized)
            _window.WindowState = WindowState.Normal;
        _window.Activate();
    }

    private void StartQuickScan()
    {
        if (_main?.Pages.OfType<ScanViewModel>().FirstOrDefault() is not { } scan)
            return;
        ShowWindow("page=scan");
        scan.Prepare(Core.History.HistoryScanType.Quick);
        if (scan.StartCommand.CanExecute(null))
            scan.StartCommand.Execute(null);
    }

    private void OnWindowClosing(object? sender, WindowClosingEventArgs e)
    {
        if (_exiting)
            return;
        if (_services?.Settings.Current.CloseToTray == true)
        {
            // Cerrar la ventana la oculta: la protección sigue en la bandeja.
            e.Cancel = true;
            _window?.Hide();
            return;
        }
        e.Cancel = true;
        _ = ExitAsync();
    }

    /// <summary>"Salir": detiene tiempo real, clamd y el canal de instancia única, y cierra la app.</summary>
    private async Task ExitAsync()
    {
        if (_exiting)
            return;
        _exiting = true;
        _backgroundStop.Cancel();
        _signatureUpdater?.Dispose();
        _tray?.Dispose();
        _window?.Close();
        try
        {
            // Un análisis en curso se cancela y se espera: así queda en el historial y no pierde el motor a medias.
            if (_services?.Scans.Current is { IsActive: true } scan)
            {
                scan.Cancel();
                try { await scan.Completion.WaitAsync(TimeSpan.FromSeconds(15)); }
                catch (TimeoutException) { }
            }
            if (_protection is not null)
                await _protection.DisposeAsync();
            // Si no se apaga, el clamd propio quedaría vivo ocupando memoria.
            if (_services is not null)
                await _services.Engine.DisposeAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(20));
            if (Instance is not null)
                await Instance.DisposeAsync();
        }
        catch (Exception ex)
        {
            System.Diagnostics.Trace.WriteLine("Salir: " + ex);
        }
        _desktop?.Shutdown();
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

    internal static MainWindowViewModel CreateMainViewModel(AppServices services, IDialogs dialogs, IProtectionControl protection)
    {
        var scan = new ScanViewModel(services.Scans, services.Engine, services.Settings, services.Quarantine, dialogs);
        MainWindowViewModel? main = null;
        var updates = new AppUpdateService();
        var appUpdate = new AppUpdateViewModel(ct => updates.CheckAsync(AppLinks.Version, ct), updates.DownloadAsync, services.Settings);
        var dashboard = new DashboardViewModel(services.Engine, services.History, services.Quarantine, type =>
        {
            scan.Prepare(type);
            main?.NavigateTo<ScanViewModel>();
        })
        {
            Protection = new ProtectionCardViewModel(protection, services.Settings) { OpenSettings = () => main?.NavigateTo<ProtectionSettingsViewModel>() },
            AppUpdate = appUpdate,
        };
        var scheduler = new SchedulerViewModel(services.Settings, dialogs, protection.StartScheduledAsync);
        var settings = new ProtectionSettingsViewModel(services.Settings, protection, dialogs)
        {
            AppUpdate = appUpdate,
            Paths = services.Paths,
            EngineFolder = () => Path.GetDirectoryName(services.Engine.Installation?.ClamdPath ?? services.Engine.Installation?.ClamscanPath),
        };
        var quarantine = new QuarantineViewModel(services.Quarantine, services.History, dialogs);
        main = new MainWindowViewModel([dashboard, scan, quarantine, new HistoryViewModel(services.History, services.Paths.LogsDir, dialogs), scheduler, settings]);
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
            main.EngineVersion = EngineService.ShortVersion(e.ClamdVersion);
            main.EngineVersionDetail = e.ClamdVersion ?? "";
            var detail = new List<string>();
            if (e.Installation?.ClamdPath is { } clamdPath)
                detail.Add(Strings.Format("AdvEngineExe", clamdPath));
            if (e.EndpointText is { } listen)
                detail.Add(Strings.Format("AdvEngineListen", listen));
            if (!string.IsNullOrEmpty(e.ClamdVersion))
                detail.Add(e.ClamdVersion);
            main.EngineDetail = string.Join(Environment.NewLine, detail);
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
