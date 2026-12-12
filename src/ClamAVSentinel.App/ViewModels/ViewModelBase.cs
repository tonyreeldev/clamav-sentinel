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
}
