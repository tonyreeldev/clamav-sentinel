using Avalonia.Markup.Xaml;
using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.Localization;

/// <summary>
/// <c>{l:Tr Clave}</c> en XAML: texto de Strings.resx en el idioma activo. El idioma se fija al arrancar
/// (cambiarlo en Ajustes pide reiniciar la ventana), así que no hace falta un enlace dinámico.
/// </summary>
public sealed class TrExtension(string key) : MarkupExtension
{
    public string Key { get; set; } = key;

    public override object ProvideValue(IServiceProvider serviceProvider) => Strings.Get(Key);
}
