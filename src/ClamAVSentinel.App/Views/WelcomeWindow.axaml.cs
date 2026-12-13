using Avalonia.Controls;
using Avalonia.Interactivity;
using ClamAVSentinel.App.Services;

namespace ClamAVSentinel.App.Views;

/// <summary>Bienvenida de la primera vez: qué hace la app, sus límites y el enlace de donaciones.</summary>
public partial class WelcomeWindow : Window
{
    public WelcomeWindow()
    {
        InitializeComponent();
        // En Windows ClamAV viene en el instalador; en macOS (por ahora) se instala con Homebrew.
        if (OperatingSystem.IsMacOS())
        {
            ClamAvTitle.Text = Core.Localization.Strings.Get("WelcomeClamAvTitleMac");
            ClamAvBody.Text = Core.Localization.Strings.Get("WelcomeClamAvBodyMac");
        }
    }

    private void OnStart(object? sender, RoutedEventArgs e) => Close();

    private void OnKofi(object? sender, RoutedEventArgs e) => AppLinks.Open(this, AppLinks.Kofi);
}
