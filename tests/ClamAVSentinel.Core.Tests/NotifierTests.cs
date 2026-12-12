using ClamAVSentinel.Core.Notifications;

namespace ClamAVSentinel.Core.Tests;

public class NotifierTests
{
    [Fact]
    public void NullNotifier_SiempreDevuelveFalse_YNuncaActiva()
    {
        INotifier notifier = new NullNotifier();
        var activated = false;
        notifier.Activated += _ => activated = true;

        Assert.False(notifier.Show(new AppNotification("Título", "Texto", NotificationSeverity.Threat, "page=quarantine")));
        Assert.False(notifier.Show(new AppNotification("", "", NotificationSeverity.Info)));
        Assert.False(activated);
    }

    [Fact]
    public void AppNotification_ArgumentoDeAccionOpcional()
    {
        var n = new AppNotification("T", "B", NotificationSeverity.Warning);
        Assert.Null(n.ActionArgument);
        Assert.Equal(n, new AppNotification("T", "B", NotificationSeverity.Warning, null));
    }
}
