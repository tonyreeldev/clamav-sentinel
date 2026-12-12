using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.ViewModels;

public partial class HistoryViewModel : PageViewModel
{
    public override string Title => Strings.Get("PageHistoryTitle");
    public override string IconKey => "history";
    public override string NavTitle => Strings.Get("NavHistory");
}
