using System.Collections.ObjectModel;
using ClamAVSentinel.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    public MainWindowViewModel(IEnumerable<PageViewModel> pages)
    {
        Pages = new ObservableCollection<PageViewModel>(pages);
        _currentPage = Pages[0];
        foreach (var page in Pages)
            page.Navigate = type => CurrentPage = Pages.FirstOrDefault(type.IsInstanceOfType) ?? CurrentPage;
    }

    public ObservableCollection<PageViewModel> Pages { get; }

    [ObservableProperty] private PageViewModel _currentPage;

    /// <summary>Barra lateral solo con íconos (ventana estrecha).</summary>
    [ObservableProperty] private bool _isCompact;

    /// <summary>El contenido tiene ancho para dos columnas; se reparte a todas las páginas.</summary>
    [ObservableProperty] private bool _isTwoColumns = true;

    partial void OnAdvancedModeChanged(bool value)
    {
        foreach (var page in Pages)
            page.AdvancedMode = value;
    }

    partial void OnIsTwoColumnsChanged(bool value)
    {
        foreach (var page in Pages)
            page.IsTwoColumns = value;
    }

    /// <summary>Muestra detalles técnicos de ClamAV (rutas, comandos, revisiones CVD).</summary>
    [ObservableProperty] private bool _advancedMode;

    [ObservableProperty] private string _engineStatusText = Strings.Get("EngineStopped");

    /// <summary>ok / warning / error: color del punto de estado del motor.</summary>
    [ObservableProperty] private string _engineStatusKind = "warning";

    [ObservableProperty] private string _engineVersion = "";
    [ObservableProperty] private string _engineVersionDetail = "";

    /// <summary>Modo avanzado: ejecutable de clamd y dónde escucha.</summary>
    [ObservableProperty] private string _engineDetail = "";

    [ObservableProperty] private string _signaturesText = Strings.Get("SignaturesNone");

    [ObservableProperty] private int _quarantineCount;

    public string PlatformName =>
        OperatingSystem.IsWindows() ? "Windows" : OperatingSystem.IsMacOS() ? "macOS" : "Linux";

    public string Subtitle => $"Avalonia UI · {PlatformName}";

    [RelayCommand]
    private void Navigate(PageViewModel page) => CurrentPage = page;

    public void NavigateTo<T>() where T : PageViewModel
    {
        var page = Pages.OfType<T>().FirstOrDefault();
        if (page is not null)
            CurrentPage = page;
    }
}
