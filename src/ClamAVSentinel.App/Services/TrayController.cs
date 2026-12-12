using Avalonia;
using Avalonia.Controls;
using Avalonia.Platform;
using Avalonia.Threading;
using ClamAVSentinel.Core.Localization;

namespace ClamAVSentinel.App.Services;

/// <summary>
/// Ícono de la bandeja (spec 5.4): color según el estado real (<see cref="TrayStatus"/>), clic para abrir la ventana y
/// menú con Abrir, Análisis rápido, Pausar/Reanudar el tiempo real y Salir.
/// </summary>
public sealed class TrayController : IDisposable
{
    private readonly ProtectionService _protection;
    private readonly TrayIcon _icon;
    private readonly NativeMenuItem _pause;
    private readonly Dictionary<TrayLevel, WindowIcon> _icons = [];
    private TrayLevel? _shown;

    public TrayController(ProtectionService protection, Action open, Action quickScan, Action exit)
    {
        _protection = protection;
        var openItem = new NativeMenuItem(Strings.Get("TrayOpen"));
        openItem.Click += (_, _) => open();
        var scanItem = new NativeMenuItem(Strings.Get("TrayQuickScan"));
        scanItem.Click += (_, _) => quickScan();
        _pause = new NativeMenuItem(Strings.Get("TrayPause"));
        _pause.Click += (_, _) => TogglePause();
        var exitItem = new NativeMenuItem(Strings.Get("TrayExit"));
        exitItem.Click += (_, _) => exit();

        var menu = new NativeMenu();
        menu.Items.Add(openItem);
        menu.Items.Add(scanItem);
        menu.Items.Add(_pause);
        menu.Items.Add(new NativeMenuItemSeparator());
        menu.Items.Add(exitItem);

        _icon = new TrayIcon { Menu = menu, IsVisible = true };
        _icon.Clicked += (_, _) => open();
        if (Application.Current is { } app)
            TrayIcon.SetIcons(app, [_icon]);

        protection.Changed += (_, _) => Dispatcher.UIThread.Post(Refresh);
        Refresh();
    }

    public void Refresh()
    {
        var level = _protection.TrayLevel;
        if (_shown != level)
        {
            _icon.Icon = IconFor(level);
            _shown = level;
        }
        _icon.ToolTipText = Strings.Get(TrayStatus.TooltipKey(level));
        var paused = _protection.RealTime.PausedUntil is not null;
        _pause.Header = Strings.Get(paused ? "TrayResume" : "TrayPause");
        _pause.IsEnabled = _protection.RealTime.State != Core.RealTime.RealTimeState.Off;
    }

    private void TogglePause()
    {
        if (_protection.RealTime.PausedUntil is not null)
            _protection.RealTime.Resume();
        else
            _protection.RealTime.PauseFor(TimeSpan.FromHours(1));
        Refresh();
    }

    private WindowIcon IconFor(TrayLevel level)
    {
        if (!_icons.TryGetValue(level, out var icon))
        {
            using var stream = AssetLoader.Open(new Uri(TrayStatus.IconAsset(level)));
            icon = new WindowIcon(stream);
            _icons[level] = icon;
        }
        return icon;
    }

    public void Dispose()
    {
        _icon.IsVisible = false;
        _icon.Dispose();
    }
}
