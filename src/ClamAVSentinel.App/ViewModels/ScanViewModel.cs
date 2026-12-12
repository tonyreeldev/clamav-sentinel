using ClamAVSentinel.Core.History;
using ClamAVSentinel.Core.Localization;
using CommunityToolkit.Mvvm.ComponentModel;

namespace ClamAVSentinel.App.ViewModels;

public partial class ScanViewModel : PageViewModel
{
    public override string Title => Strings.Get("PageScanTitle");
    public override string IconKey => "radar";
    public override string NavTitle => Strings.Get("NavScan");

    /// <summary>Tipo de análisis elegido desde el panel (null = que elija el usuario).</summary>
    [ObservableProperty] private HistoryScanType? _selectedType;

    /// <summary>Deja preparada la pantalla con el tipo pedido desde otra página.</summary>
    public virtual void Prepare(HistoryScanType? type) => SelectedType = type;
}
