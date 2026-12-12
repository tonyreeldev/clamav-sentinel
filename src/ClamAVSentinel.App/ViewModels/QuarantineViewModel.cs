using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.ViewModels;

public partial class QuarantineViewModel : PageViewModel
{
    public override string Title => Strings.Get("PageQuarantineTitle");
    public override string IconKey => "inventory_2";
    public override string NavTitle => Strings.Get("NavQuarantine");
}
