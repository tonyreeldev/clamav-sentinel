namespace ClamAVSentinel.Core.Notifications;

/// <summary>Notificaciones nativas del SO (spec 5.5).</summary>
public interface INotifier
{
    /// <summary>
    /// Muestra la notificación. Devuelve false si el SO la rechazó (notificaciones desactivadas, sin registro) o no
    /// hay soporte; entonces la app usa su plan B dentro de la ventana. Nunca lanza.
    /// </summary>
    bool Show(AppNotification notification);

    /// <summary>
    /// El usuario hizo clic en una notificación de este proceso; recibe su <see cref="AppNotification.ActionArgument"/>.
    /// Puede llegar desde un hilo que no es el de la interfaz: quien se suscribe debe pasar al hilo de la UI.
    /// No todos los SO lo admiten (macOS con osascript no avisa del clic).
    /// </summary>
    event Action<string?>? Activated;
}

/// <summary>Sin notificaciones del sistema (SO sin soporte): siempre devuelve false para que la app use su plan B.</summary>
public sealed class NullNotifier : INotifier
{
    public bool Show(AppNotification notification) => false;

    /// <summary>Nunca se dispara.</summary>
    public event Action<string?>? Activated
    {
        add { }
        remove { }
    }
}
