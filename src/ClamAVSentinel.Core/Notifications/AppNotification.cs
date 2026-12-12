namespace ClamAVSentinel.Core.Notifications;

/// <summary>Gravedad de una notificación: decide el sonido y el tono del aviso según el SO.</summary>
public enum NotificationSeverity
{
    /// <summary>Informativa (escaneo terminado sin amenazas, firmas al día).</summary>
    Info,

    /// <summary>Requiere atención (protección caída, firmas viejas).</summary>
    Warning,

    /// <summary>Amenaza detectada o puesta en cuarentena.</summary>
    Threat,
}

/// <summary>Notificación del sistema que la app quiere mostrar.</summary>
/// <param name="Title">Título (texto plano; cada notificador lo escapa o lo pasa como dato, nunca como código).</param>
/// <param name="Body">Texto (texto plano).</param>
/// <param name="Severity">Gravedad.</param>
/// <param name="ActionArgument">
/// Texto que la app recibe por <see cref="INotifier.Activated"/> al hacer clic (p. ej. <c>page=quarantine</c>);
/// null si hacer clic solo debe traer la ventana al frente.
/// </param>
public sealed record AppNotification(string Title, string Body, NotificationSeverity Severity, string? ActionArgument = null);
