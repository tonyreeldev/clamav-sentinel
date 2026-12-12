using System.Text;
using System.Xml;
using System.Xml.Linq;
using ClamAVSentinel.Core.Notifications;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>
/// Arma el XML del toast de Windows (esquema ToastGeneric). Función pura y sin WinRT, para probarla en cualquier SO:
/// el texto del usuario va siempre por XElement/XAttribute, que escapan <c>&lt;</c>, <c>&amp;</c> y comillas.
/// </summary>
public static class ToastXml
{
    /// <summary>XML del toast: dos líneas de texto (título y cuerpo) y <c>launch</c> con el argumento de acción.</summary>
    public static string Build(AppNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);

        var toast = new XElement("toast");
        if (notification.ActionArgument is { } action)
        {
            // Lo que llega en ToastActivatedEventArgs.Arguments al hacer clic.
            toast.Add(new XAttribute("launch", Sanitize(action)));
        }
        toast.Add(new XElement("visual",
            new XElement("binding",
                new XAttribute("template", "ToastGeneric"),
                new XElement("text", Sanitize(notification.Title)),
                new XElement("text", Sanitize(notification.Body)))));
        if (notification.Severity == NotificationSeverity.Info)
        {
            // Lo informativo no suena; avisos y amenazas usan el sonido del sistema.
            toast.Add(new XElement("audio", new XAttribute("silent", "true")));
        }

        var settings = new XmlWriterSettings { OmitXmlDeclaration = true, Indent = false };
        var sb = new StringBuilder();
        using (var writer = XmlWriter.Create(sb, settings))
        {
            toast.WriteTo(writer);
        }
        return sb.ToString();
    }

    /// <summary>
    /// Quita los caracteres que XML 1.0 no admite (controles, sustitutos sueltos): escaparlos no basta y harían
    /// fallar el XML entero. El resto se conserva tal cual.
    /// </summary>
    internal static string Sanitize(string text)
    {
        if (text.All(XmlConvert.IsXmlChar))
        {
            return text;
        }
        var sb = new StringBuilder(text.Length);
        for (var i = 0; i < text.Length; i++)
        {
            var c = text[i];
            if (XmlConvert.IsXmlChar(c))
            {
                sb.Append(c);
            }
            else if (i + 1 < text.Length && XmlConvert.IsXmlSurrogatePair(text[i + 1], c))
            {
                sb.Append(c).Append(text[i + 1]);
                i++;
            }
        }
        return sb.ToString();
    }
}
