using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Settings;

namespace ClamAVSentinel.App.Tests;

public class AppServicesTests
{
    [Fact]
    public void AlArrancar_LeeLosAjustesGuardados_YElProgramadoLosEncuentra()
    {
        var root = Path.Combine(Path.GetTempPath(), "sentinel-appservices-" + Guid.NewGuid().ToString("N"));
        try
        {
            var schedule = new ScheduledScanSettings { Time = new TimeOnly(0, 20) };
            new AppServices(new AppPaths(root)).Settings.Update(s => s with { Schedules = [schedule], WelcomeShown = true });

            // Otro arranque (como el de la tarea del SO con la app cerrada).
            var again = new AppServices(new AppPaths(root));

            Assert.True(again.Settings.Current.WelcomeShown);
            Assert.NotNull(ScheduledScans.Find(again.Settings.Current, schedule.Id, out var error, out var notFound));
            Assert.False(notFound);
            Assert.Null(error);
        }
        finally
        {
            try { Directory.Delete(root, recursive: true); } catch (IOException) { }
        }
    }
}
