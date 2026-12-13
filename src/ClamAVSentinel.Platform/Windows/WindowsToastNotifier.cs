#if WINDOWS
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using ClamAVSentinel.Core.Notifications;
using Windows.UI.Notifications;
using WinRtXmlDocument = Windows.Data.Xml.Dom.XmlDocument;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Toast nativo de Windows (WinRT <see cref="ToastNotificationManager"/>) con AUMID propio. Solo existe en el destino
/// <c>net10.0-windows10.0.19041.0</c>.
/// <para>
/// Sin instalador, Windows solo acepta toasts de un AUMID que tenga acceso directo en el menú Inicio: antes del primer
/// toast se crea (o se corrige si apunta a otro ejecutable) <c>ClamAV Sentinel.lnk</c> con System.AppUserModel.ID.
/// </para>
/// <para>
/// Activación: solo se atiende el clic mientras este proceso sigue vivo (<see cref="ToastNotification.Activated"/>),
/// y el argumento llega por <see cref="Activated"/>. Si la app ya se cerró, el clic en el toast (o en el Centro de
/// actividades) simplemente abre la app por su AUMID, sin argumento: la activación COM en frío
/// (INotificationActivationCallback) queda fuera de esta etapa.
/// </para>
/// </summary>
[SupportedOSPlatform("windows10.0.10240.0")]
public sealed class WindowsToastNotifier : INotifier
{
    /// <summary>AUMID de la app; también va en el acceso directo del menú Inicio.</summary>
    public const string DefaultAppUserModelId = "TonyReel.ClamAVSentinel";

    /// <summary>Nombre visible del acceso directo (y del remitente del toast).</summary>
    public const string DefaultShortcutName = "ClamAV Sentinel";

    private readonly string _appUserModelId;
    private readonly string _shortcutPath;
    private readonly string? _exePath;
    private readonly object _gate = new();
    private ToastNotifier? _notifier;
    private bool _registrationFailed;

    /// <summary>Notificador de la app: AUMID y acceso directo por defecto, destino = el ejecutable actual.</summary>
    public WindowsToastNotifier()
        : this(DefaultAppUserModelId, StartMenuShortcut.DefaultPath(DefaultShortcutName), Environment.ProcessPath)
    {
    }

    /// <summary>Con AUMID, acceso directo y ejecutable explícitos (pruebas en vivo con un AUMID aparte).</summary>
    public WindowsToastNotifier(string appUserModelId, string shortcutPath, string? exePath)
    {
        _appUserModelId = appUserModelId;
        _shortcutPath = shortcutPath;
        _exePath = exePath;
    }

    public event Action<string?>? Activated;

    public bool Show(AppNotification notification)
    {
        try
        {
            var notifier = GetNotifier();
            if (notifier is null || !IsEnabled(notifier))
            {
                // Desactivadas por el usuario, por directiva o AUMID sin registrar: plan B en la ventana.
                System.Diagnostics.Trace.WriteLine("Notificación no mostrada: desactivadas o sin registro.");
                return false;
            }

            var xml = new WinRtXmlDocument();
            xml.LoadXml(ToastXml.Build(notification));
            var toast = new ToastNotification(xml);
            toast.Activated += OnToastActivated;
            notifier.Show(toast);
            return true;
        }
        catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or IOException or ArgumentException)
        {
            System.Diagnostics.Trace.WriteLine("Notificación no mostrada: " + ex);
            return false;
        }
    }

    /// <summary>HRESULT de ERROR_NOT_FOUND ("Elemento no encontrado").</summary>
    internal const int ErrorNotFound = unchecked((int)0x80070490);

    /// <summary>
    /// Si el usuario o una directiva las desactivó. En apps sin paquete, Windows responde ERROR_NOT_FOUND hasta que el
    /// AUMID muestra su primera notificación (probado el 12/12/2026 en Windows 11): eso no es "desactivadas", así que
    /// se muestra igual (antes la app nunca mostraba la primera y por tanto ninguna).
    /// </summary>
    internal static bool IsEnabled(ToastNotifier notifier)
    {
        try
        {
            return notifier.Setting == NotificationSetting.Enabled;
        }
        catch (COMException ex) when (ex.HResult == ErrorNotFound)
        {
            return true;
        }
    }

    private ToastNotifier? GetNotifier()
    {
        lock (_gate)
        {
            if (_notifier is not null || _registrationFailed)
            {
                return _notifier;
            }
            try
            {
                if (_exePath is not null)
                {
                    StartMenuShortcut.Ensure(_shortcutPath, _exePath, _appUserModelId);
                    RegisterDisplayInfo(_appUserModelId, DefaultShortcutName, _exePath);
                }
                // La ventana y la barra de tareas usan el mismo AUMID que el acceso directo.
                _ = SetCurrentProcessExplicitAppUserModelID(_appUserModelId);
                _notifier = ToastNotificationManager.CreateToastNotifier(_appUserModelId);
            }
            catch (Exception ex) when (ex is COMException or InvalidOperationException or UnauthorizedAccessException or IOException or ArgumentException)
            {
                // No se reintenta en cada aviso: sin registro no habrá toasts en esta sesión.
                _registrationFailed = true;
            }
            return _notifier;
        }
    }

    private void OnToastActivated(ToastNotification sender, object args)
    {
        // Llega en un hilo de WinRT; el suscriptor pasa al hilo de la interfaz.
        var argument = (args as ToastActivatedEventArgs)?.Arguments;
        Activated?.Invoke(string.IsNullOrEmpty(argument) ? null : argument);
    }

    /// <summary>
    /// Nombre e ícono del remitente en HKCU\Software\Classes\AppUserModelId\&lt;AUMID&gt; (lo que Windows muestra en la
    /// notificación y en Configuración &gt; Notificaciones). El desinstalador borra la clave.
    /// </summary>
    private static void RegisterDisplayInfo(string appUserModelId, string displayName, string exePath)
    {
        using var key = Microsoft.Win32.Registry.CurrentUser.CreateSubKey(@"Software\Classes\AppUserModelId\" + appUserModelId);
        if (!string.Equals(key.GetValue("DisplayName") as string, displayName, StringComparison.Ordinal))
            key.SetValue("DisplayName", displayName);
        if (!string.Equals(key.GetValue("IconUri") as string, exePath, StringComparison.OrdinalIgnoreCase))
            key.SetValue("IconUri", exePath);
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SetCurrentProcessExplicitAppUserModelID(string appId);
}
#endif
