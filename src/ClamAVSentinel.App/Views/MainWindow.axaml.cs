using Avalonia;
using Avalonia.Controls;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.App.ViewModels;
using ClamAVSentinel.Core.Settings;
using CorePlacement = ClamAVSentinel.Core.Settings.WindowPlacement;
using Placement = ClamAVSentinel.App.Services.WindowPlacement;

namespace ClamAVSentinel.App.Views;

public partial class MainWindow : Window
{
    private SettingsStore? _settings;

    public MainWindow()
    {
        InitializeComponent();
        // El diseño adaptable depende del ancho real de la ventana, no de la resolución de la pantalla.
        this.GetObservable(BoundsProperty).Subscribe(new BoundsObserver(this));
    }

    /// <summary>Tamaño y posición: estándar la primera vez, lo guardado después (spec 6.3).</summary>
    public void Attach(SettingsStore settings)
    {
        _settings = settings;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Opened += (_, _) => PlaceWindow(settings.Current.WindowPlacement);
        Closing += (_, _) => SavePlacement();
    }

    private void PlaceWindow(CorePlacement? saved)
    {
        if (Screens.Primary is not { } primary)
            return;
        // Cada pantalla se evalúa en sus propias unidades lógicas (píxeles / escala) para respetar el DPI de cada una.
        foreach (var screen in Screens.All.OrderByDescending(s => s == primary))
        {
            var s = screen.Scaling;
            var area = new LogicalRect(screen.WorkingArea.X / s, screen.WorkingArea.Y / s, screen.WorkingArea.Width / s, screen.WorkingArea.Height / s);
            SavedPlacement? candidate = saved is null ? null : new(saved.X / s, saved.Y / s, saved.Width, saved.Height, saved.Maximized);
            var (bounds, maximized) = Placement.Resolve(candidate, [area], area);
            var onThisScreen = saved is not null && bounds.X == candidate!.X && bounds.Y == candidate.Y;
            if (saved is not null && !onThisScreen && screen != Screens.All.Last())
                continue;
            if (saved is not null && !onThisScreen)
            {
                // No cayó en ninguna pantalla conectada: centrar en la principal.
                s = primary.Scaling;
                area = new LogicalRect(primary.WorkingArea.X / s, primary.WorkingArea.Y / s, primary.WorkingArea.Width / s, primary.WorkingArea.Height / s);
                bounds = Placement.Centered(area);
            }
            Width = bounds.Width;
            Height = bounds.Height;
            Position = new PixelPoint((int)(bounds.X * s), (int)(bounds.Y * s));
            if (maximized)
                WindowState = WindowState.Maximized;
            return;
        }
    }

    private void SavePlacement()
    {
        if (_settings is null)
            return;
        var maximized = WindowState == WindowState.Maximized;
        var current = _settings.Current.WindowPlacement;
        // Maximizada: se guarda el tamaño normal anterior para volver a él al desmaximizar.
        var placement = maximized && current is not null
            ? current with { Maximized = true }
            : new CorePlacement { X = Position.X, Y = Position.Y, Width = Width, Height = Height, Maximized = maximized };
        _settings.Update(s => s with { WindowPlacement = placement });
    }

    private void OnWidthChanged(double width)
    {
        if (DataContext is MainWindowViewModel vm)
        {
            vm.IsCompact = LayoutBreakpoints.IsCompactSidebar(width);
            // Ancho útil = ventana − barra lateral − márgenes del contenido (24 + 24).
            vm.IsTwoColumns = LayoutBreakpoints.IsTwoColumns(width - (vm.IsCompact ? 64 : 240) - 48);
        }
    }

    private sealed class BoundsObserver(MainWindow owner) : IObserver<Rect>
    {
        public void OnNext(Rect value) => owner.OnWidthChanged(value.Width);
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
