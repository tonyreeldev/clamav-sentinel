using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.ViewModels;

public partial class ScanViewModel : PageViewModel
{
    public override string Title => Strings.Get("PageScanTitle");
    public override string IconKey => "radar";
    public override string NavTitle => Strings.Get("NavScan");
}
