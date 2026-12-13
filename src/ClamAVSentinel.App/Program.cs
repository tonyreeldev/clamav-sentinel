using Avalonia;
using Avalonia.Controls;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Instance;
using ClamAVSentinel.Core.Paths;
using ClamAVSentinel.Core.Startup;
using ClamAVSentinel.Platform;

namespace ClamAVSentinel.App;

/// <summary>Argumentos de la línea de órdenes.</summary>
/// <param name="Background"><c>--background</c>: arranque con el sistema, solo bandeja.</param>
/// <param name="ScheduledId"><c>--scheduled &lt;id&gt;</c>: lo lanza la tarea del SO.</param>
/// <param name="Exit"><c>--exit</c>: cierra la copia abierta (desinstalador); si no hay ninguna, no hace nada.</param>
internal sealed record LaunchOptions(bool Background, Guid? ScheduledId, bool Exit = false)
{
    public const string ScheduledArgument = "--scheduled";
    public const string ExitArgument = "--exit";

    public static LaunchOptions Parse(IReadOnlyList<string> args)
    {
        var background = false;
        var exit = false;
        Guid? scheduled = null;
        for (var i = 0; i < args.Count; i++)
        {
            if (string.Equals(args[i], StartupSync.BackgroundArgument, StringComparison.OrdinalIgnoreCase))
                background = true;
            else if (string.Equals(args[i], ExitArgument, StringComparison.OrdinalIgnoreCase))
                exit = true;
            else if (string.Equals(args[i], ScheduledArgument, StringComparison.OrdinalIgnoreCase)
                && i + 1 < args.Count && Guid.TryParse(args[i + 1], out var id))
            {
                scheduled = id;
                i++;
            }
        }
        return new LaunchOptions(background, scheduled, exit);
    }
}

internal static class Program
{
    [STAThread]
    public static int Main(string[] args)
    {
        var options = LaunchOptions.Parse(args);
        var paths = AppPaths.ForCurrentUser();
        paths.EnsureCreated();
        var instance = SingleInstance.ForCurrentUser(paths);

        if (options.Exit)
        {
            // Sin ventana: solo se avisa a la copia abierta, que se cierra como con "Salir".
            var delivered = !instance.TryAcquire() && instance.SendAsync(InstanceCommand.Exit()).GetAwaiter().GetResult();
            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
            // La abierta responde antes de cerrarse: se espera a que suelte la instancia (cancela el análisis y apaga
            // su clamd). Sin esto el desinstalador la mataba a la fuerza a mitad del cierre y clamd quedaba vivo.
            if (delivered)
                WaitForExit(paths, ExitWait);
            return 0;
        }

        if (!instance.TryAcquire())
        {
            // Ya hay una abierta: se le pasa la orden (mostrarse o correr el programado) y esta sale.
            var command = options.ScheduledId is { } id ? InstanceCommand.ScanScheduled(id) : InstanceCommand.Show();
            var delivered = instance.SendAsync(command).GetAwaiter().GetResult();
            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
            if (delivered)
                return 0;
            if (options.ScheduledId is null)
            {
                Console.Error.WriteLine(Core.Localization.Strings.Get("InstanceNotResponding"));
                return 1;
            }
            // La abierta no responde: el programado corre igual, sin ventana.
        }
        else if (options.ScheduledId is not null)
        {
            // Sin ventana no se retiene la instancia: si el usuario abre la app mientras tanto, abre normal.
            instance.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }

        if (options.ScheduledId is { } scheduledId)
            return RunScheduled(paths, scheduledId);

        App.Instance = instance;
        App.StartInBackground = options.Background;
        return BuildAvaloniaApp().StartWithClassicDesktopLifetime(args, ShutdownMode.OnExplicitShutdown);
    }

    /// <summary>Lo más que tarda "Salir": 15 s para el análisis en curso y 20 s para apagar clamd, con margen.</summary>
    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(45);

    private static void WaitForExit(AppPaths paths, TimeSpan timeout)
    {
        var deadline = DateTime.UtcNow + timeout;
        while (DateTime.UtcNow < deadline)
        {
            if (!IsAppRunning(paths))
                return;
            Thread.Sleep(250);
        }
    }

    private static int RunScheduled(AppPaths paths, Guid id)
    {
        var services = new AppServices(paths);
        App.ApplyLanguage(services.Settings.Current);
        var notifier = PlatformDefaults.CreateNotifier(services.Engine.Runner);
        return ScheduledScans.RunHeadlessAsync(services, notifier, id, Environment.ProcessPath, () => IsAppRunning(paths)).GetAwaiter().GetResult();
    }

    /// <summary>Hay otra copia con ventana (o en la bandeja): tiene tomada la instancia única.</summary>
    private static bool IsAppRunning(AppPaths paths)
    {
        var probe = SingleInstance.ForCurrentUser(paths);
        var free = probe.TryAcquire();
        probe.DisposeAsync().AsTask().GetAwaiter().GetResult();
        return !free;
    }

    public static AppBuilder BuildAvaloniaApp() =>
        AppBuilder.Configure<App>().UsePlatformDetect().LogToTrace();
}
