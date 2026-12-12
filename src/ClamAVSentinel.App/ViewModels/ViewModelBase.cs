using CommunityToolkit.Mvvm.ComponentModel;

namespace ClamAVSentinel.App.ViewModels;

public abstract class ViewModelBase : ObservableObject;

/// <summary>Pantalla de la barra lateral: título para la cabecera y clave del ícono (Icons.axaml).</summary>
public abstract partial class PageViewModel : ViewModelBase
{
    public abstract string Title { get; }
    public abstract string IconKey { get; }

    /// <summary>Nombre corto en la barra lateral (el título de la cabecera puede ser más largo).</summary>
    public abstract string NavTitle { get; }

    /// <summary>Insignia junto al título de la cabecera (p. ej. "Protegido", "En curso · 64 %"); nula = sin insignia.</summary>
    [ObservableProperty] private string? _badgeText;

    /// <summary>success / warning / error / info: clase de estilo de la insignia.</summary>
    [ObservableProperty] private string _badgeKind = "info";

    /// <summary>Contador junto al nombre en la barra lateral (cuarentena); 0 = oculto.</summary>
    [ObservableProperty] private int _navCount;

    /// <summary>Ir a otra página (lo asigna la ventana principal).</summary>
    public Action<Type>? Navigate { get; set; }

    /// <summary>Hay ancho para dos columnas (spec 6.3); lo actualiza la ventana al cambiar de tamaño.</summary>
    [ObservableProperty] private bool _isTwoColumns = true;

    /// <summary>Modo avanzado de la ventana: muestra detalles técnicos (comandos, rutas).</summary>
    [ObservableProperty] private bool _advancedMode;

    /// <summary>Botones de la cabecera de esta página.</summary>
    public virtual IReadOnlyList<HeaderAction> HeaderActions => [];
}

/// <summary>Botón de la cabecera de la página (como "Exportar informe" o "Vaciar cuarentena" en el diseño).</summary>
/// <param name="Kind">"" = secundario, "primary" o "danger".</param>
public sealed record HeaderAction(string Text, System.Windows.Input.ICommand Command, string Kind = "");
