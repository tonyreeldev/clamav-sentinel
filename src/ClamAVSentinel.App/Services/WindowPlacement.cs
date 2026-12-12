namespace ClamAVSentinel.App.Services;

/// <summary>Rectángulo en píxeles lógicos (ya divididos por la escala de la pantalla).</summary>
public readonly record struct LogicalRect(double X, double Y, double Width, double Height)
{
    public double Right => X + Width;
    public double Bottom => Y + Height;

    public bool Intersects(LogicalRect other, double minWidth, double minHeight) =>
        Math.Min(Right, other.Right) - Math.Max(X, other.X) >= minWidth &&
        Math.Min(Bottom, other.Bottom) - Math.Max(Y, other.Y) >= minHeight;
}

/// <summary>Posición guardada de la ventana (ajustes).</summary>
public sealed record SavedPlacement(double X, double Y, double Width, double Height, bool Maximized);

/// <summary>
/// Tamaño y posición de la ventana. Funciones puras para poder probarlas sin pantallas reales:
/// la ventana abre con un tamaño estándar de app de escritorio y nunca ocupa casi toda la pantalla (spec 6.3).
/// </summary>
public static class WindowPlacement
{
    public const double StandardWidth = 1120;
    public const double StandardHeight = 720;
    public const double MinWidth = 860;
    public const double MinHeight = 560;
    public const double MaxWorkAreaFraction = 0.85;

    /// <summary>Tamaño inicial: el estándar, recortado al 85 % del área de trabajo pero nunca bajo el mínimo.</summary>
    public static (double Width, double Height) InitialSize(LogicalRect workArea)
    {
        var width = Math.Max(Math.Min(StandardWidth, workArea.Width * MaxWorkAreaFraction), Math.Min(MinWidth, workArea.Width));
        var height = Math.Max(Math.Min(StandardHeight, workArea.Height * MaxWorkAreaFraction), Math.Min(MinHeight, workArea.Height));
        return (Math.Round(width), Math.Round(height));
    }

    /// <summary>Rectángulo centrado en el área de trabajo con el tamaño inicial.</summary>
    public static LogicalRect Centered(LogicalRect workArea)
    {
        var (w, h) = InitialSize(workArea);
        return new LogicalRect(
            Math.Round(workArea.X + (workArea.Width - w) / 2),
            Math.Round(workArea.Y + (workArea.Height - h) / 2),
            w, h);
    }

    /// <summary>
    /// Devuelve dónde abrir: la posición guardada si sigue cayendo en alguna pantalla conectada (ajustada a ella),
    /// o centrada en la principal si el monitor ya no existe o no hay nada guardado.
    /// </summary>
    public static (LogicalRect Bounds, bool Maximized) Resolve(
        SavedPlacement? saved, IReadOnlyList<LogicalRect> workAreas, LogicalRect primary)
    {
        if (saved is null || saved.Width <= 0 || saved.Height <= 0)
            return (Centered(primary), false);

        var rect = new LogicalRect(saved.X, saved.Y, saved.Width, saved.Height);
        foreach (var area in workAreas)
        {
            // Basta con que se vea un trozo de la barra de título para que el usuario pueda recuperarla.
            var titleBar = rect with { Height = Math.Min(40, rect.Height) };
            if (!titleBar.Intersects(area, minWidth: 80, minHeight: 10))
                continue;
            return (FitInto(rect, area), saved.Maximized);
        }
        return (Centered(primary), saved.Maximized);
    }

    /// <summary>Encoge la ventana si no cabe y la mueve para que quede dentro del área.</summary>
    private static LogicalRect FitInto(LogicalRect rect, LogicalRect area)
    {
        var w = Math.Clamp(rect.Width, Math.Min(MinWidth, area.Width), area.Width);
        var h = Math.Clamp(rect.Height, Math.Min(MinHeight, area.Height), area.Height);
        var x = Math.Clamp(rect.X, area.X, area.Right - w);
        var y = Math.Clamp(rect.Y, area.Y, area.Bottom - h);
        return new LogicalRect(x, y, w, h);
    }
}
