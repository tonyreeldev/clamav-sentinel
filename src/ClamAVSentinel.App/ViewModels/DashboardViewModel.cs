using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.ViewModels;

public partial class DashboardViewModel : PageViewModel
{
    public override string Title => Strings.Get("PageDashboardTitle");
    public override string IconKey => "dashboard";
    public override string NavTitle => Strings.Get("NavDashboard");
}
