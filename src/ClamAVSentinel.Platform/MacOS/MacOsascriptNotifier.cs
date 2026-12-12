using ClamAVSentinel.Core.Engine;
using ClamAVSentinel.Core.Notifications;

namespace ClamAVSentinel.Platform.MacOS;

/// <summary>
/// Notificación de macOS con <c>osascript display notification</c> (la app sin empaquetar no puede usar
/// UNUserNotificationCenter; queda para la etapa 3 con el .app firmado).
/// <para>
/// El script es fijo y el título y el texto van como argumentos (<c>argv</c>): lo que escriba el usuario nunca se
/// interpola en AppleScript. El clic no se puede atender (la notificación pertenece a Script Editor/osascript), así
/// que <see cref="Activated"/> nunca se dispara. Show devuelve true si osascript arrancó; si el usuario desactivó las
/// notificaciones, osascript no lo informa.
/// </para>
/// </summary>
public sealed class MacOsascriptNotifier(IProcessRunner runner) : INotifier
{
    internal const string OsascriptPath = "/usr/bin/osascript";

    private static readonly TimeSpan ExitWait = TimeSpan.FromSeconds(15);

    /// <summary>Nunca se dispara (osascript no informa del clic).</summary>
    public event Action<string?>? Activated
    {
        add { }
        remove { }
    }

    public bool Show(AppNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        IRunningProcess process;
        try
        {
            process = runner.Start(BuildRequest(notification));
        }
        catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            return false;
        }
        _ = ReapAsync(process);
        return true;
    }

    /// <summary>Petición a osascript: script fijo con <c>-e</c> y los datos solo en argv.</summary>
    internal static ProcessRequest BuildRequest(AppNotification notification) =>
        new(OsascriptPath,
        [
            "-e", "on run argv",
            "-e", "display notification (item 2 of argv) with title (item 1 of argv)",
            "-e", "end run",
            GuardLeadingDash(notification.Title),
            notification.Body,
        ]);

    /// <summary>
    /// osascript lee sus opciones con getopt hasta el primer argumento que no empieza con "-": un título así se
    /// tomaría como opción. Se antepone un espacio (invisible en la notificación). El texto va después y ya no se lee
    /// como opción.
    /// </summary>
    internal static string GuardLeadingDash(string text) => text.StartsWith('-') ? " " + text : text;

    private static async Task ReapAsync(IRunningProcess process)
    {
        using (process)
        {
            using var cts = new CancellationTokenSource(ExitWait);
            try
            {
                await process.WaitForExitAsync(cts.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                process.Kill();
            }
        }
    }
}
