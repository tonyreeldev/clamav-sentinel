using System.Runtime.Versioning;
using ClamAVSentinel.Core.Startup;
using Microsoft.Win32;

namespace ClamAVSentinel.Platform.Windows;

/// <summary>HKCU\…\Run: sin permisos de administrador y solo para el usuario actual.</summary>
/// <remarks>Las funciones puras (línea de comando) valen en cualquier SO para poder probarlas.</remarks>
public sealed class WindowsStartupRegistration : IStartupRegistration
{
    public const string DefaultKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";
    public const string DefaultValueName = "ClamAV Sentinel";

    private readonly string _keyPath;
    private readonly string _valueName;

    /// <param name="keyPath">Subclave de HKCU (otra en las pruebas para no tocar el arranque real).</param>
    public WindowsStartupRegistration(string keyPath = DefaultKeyPath, string valueName = DefaultValueName)
    {
        _keyPath = keyPath;
        _valueName = valueName;
    }

    /// <summary>Ruta entre comillas (puede tener espacios) y el argumento de arranque en segundo plano.</summary>
    public static string CommandLine(string executablePath) => $"\"{executablePath}\" {StartupSync.BackgroundArgument}";

    /// <summary>Saca la ruta del ejecutable de una línea guardada; null si no tiene la forma esperada.</summary>
    public static string? ParseExecutable(string? commandLine)
    {
        if (string.IsNullOrWhiteSpace(commandLine))
            return null;
        var s = commandLine.Trim();
        if (s.StartsWith('"'))
        {
            var end = s.IndexOf('"', 1);
            return end > 1 ? s[1..end] : null;
        }
        var space = s.IndexOf(' ');
        return space < 0 ? s : s[..space];
    }

    [SupportedOSPlatform("windows")]
    public string? RegisteredExecutable()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath);
        return ParseExecutable(key?.GetValue(_valueName) as string);
    }

    [SupportedOSPlatform("windows")]
    public void Register(string executablePath)
    {
        using var key = Registry.CurrentUser.CreateSubKey(_keyPath, writable: true);
        key.SetValue(_valueName, CommandLine(executablePath), RegistryValueKind.String);
    }

    [SupportedOSPlatform("windows")]
    public void Unregister()
    {
        using var key = Registry.CurrentUser.OpenSubKey(_keyPath, writable: true);
        key?.DeleteValue(_valueName, throwOnMissingValue: false);
    }
}
