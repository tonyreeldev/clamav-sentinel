namespace ClamAVSentinel.App.ViewModels;

/// <summary>
/// Diseño adaptable (spec 6.3). Se decide por el ancho de la ventana: con el tamaño estándar (1120) se ve como el
/// diseño; al estrecharla, la barra lateral queda en íconos y las rejillas pasan a una columna.
/// </summary>
public static class LayoutBreakpoints
{
    /// <summary>Por debajo, la barra lateral muestra solo íconos (64 px).</summary>
    public const double CompactSidebarBelow = 1000;

    /// <summary>Ancho mínimo del área de contenido para usar dos columnas (8/4 del diseño).</summary>
    public const double TwoColumnsFrom = 840;

    public static bool IsCompactSidebar(double windowWidth) => windowWidth < CompactSidebarBelow;

    public static bool IsTwoColumns(double contentWidth) => contentWidth >= TwoColumnsFrom;
}
