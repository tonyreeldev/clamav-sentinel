using System.Reflection;
using Avalonia.Controls;

namespace ClamAVSentinel.App.Services;

/// <summary>Enlaces del proyecto y versión visible.</summary>
public static class AppLinks
{
    /// <summary>Donaciones (el mismo enlace que SentryBox y el instalador).</summary>
    public const string Kofi = "https://ko-fi.com/tonyreel";

    /// <summary>"0.1.0" (sin el sufijo +commit que añade el SDK).</summary>
    public static string Version { get; } =
        (typeof(AppLinks).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? "0.0.0")
        .Split('+')[0];

    /// <summary>Abre el enlace en el navegador predeterminado.</summary>
    public static void Open(Control? from, string url)
    {
        if (TopLevel.GetTopLevel(from)?.Launcher is { } launcher)
            _ = launcher.LaunchUriAsync(new Uri(url));
    }
}
