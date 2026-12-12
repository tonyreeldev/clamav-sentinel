using Avalonia;
using Avalonia.Controls;
using ClamAVSentinel.App.ViewModels;

namespace ClamAVSentinel.App.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        // El diseño adaptable depende del ancho real de la ventana, no de la resolución de la pantalla.
        this.GetObservable(BoundsProperty).Subscribe(new BoundsObserver(this));
    }

    private void OnWidthChanged(double width)
    {
        if (DataContext is MainWindowViewModel vm)
            vm.IsCompact = LayoutBreakpoints.IsCompactSidebar(width);
    }

    private sealed class BoundsObserver(MainWindow owner) : IObserver<Rect>
    {
        public void OnNext(Rect value) => owner.OnWidthChanged(value.Width);
        public void OnCompleted() { }
        public void OnError(Exception error) { }
    }
}
