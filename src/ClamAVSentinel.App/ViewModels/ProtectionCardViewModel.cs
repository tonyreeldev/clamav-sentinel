using System.Globalization;
using ClamAVSentinel.App.Services;
using ClamAVSentinel.Core.Localization;
using ClamAVSentinel.Core.Protection;
using ClamAVSentinel.Core.RealTime;
using ClamAVSentinel.Core.Settings;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;

namespace ClamAVSentinel.App.ViewModels;

/// <summary>
/// Tarjeta "Protección" del panel (spec 5.0): modo efectivo y por qué, antivirus del equipo, estado del tiempo real
/// con su botón, banner rojo si el antivirus se apaga y los límites de la protección (nunca "100 %").
/// </summary>
public partial class ProtectionCardViewModel : ViewModelBase
{
    private readonly IProtectionControl _protection;
    private readonly SettingsStore _settings;
    private readonly bool _isMacOS;
    private readonly Action<Action> _post;

    public ProtectionCardViewModel(IProtectionControl protection, SettingsStore settings, bool? isMacOS = null, Action<Action>? post = null)
    {
        _protection = protection;
        _settings = settings;
        _isMacOS = isMacOS ?? OperatingSystem.IsMacOS();
        _post = post ?? (a => Avalonia.Threading.Dispatcher.UIThread.Post(a));
        protection.Changed += (_, _) => _post(Refresh);
        settings.Changed += (_, _) => _post(Refresh);
        Refresh();
    }

    /// <summary>Ir a la pantalla de ajustes de protección (lo asigna el panel).</summary>
    public Action? OpenSettings { get; set; }

    [ObservableProperty] private string _modeText = "";
    /// <summary>success / warning / error / info: color de la insignia del modo.</summary>
    [ObservableProperty] private string _kind = "info";
    [ObservableProperty] private string _reasonText = "";
    [ObservableProperty] private string _antivirusText = "";
    [ObservableProperty] private string _realTimeText = "";
    [ObservableProperty] private string _realTimeKind = "warning";
    [ObservableProperty] private string _watchingText = "";
    [ObservableProperty] private string _watchingDetail = "";
    [ObservableProperty] private string _limitsText = "";

    /// <summary>Detalles técnicos (modo avanzado): rutas vigiladas, faltantes, contadores y fuente de la detección.</summary>
    [ObservableProperty] private string _advancedText = "";
    [ObservableProperty] private bool _antivirusLost;
    [ObservableProperty] private string _lostText = "";

    [ObservableProperty] private bool _showTurnOn;
    [ObservableProperty] private bool _showPause;
    [ObservableProperty] private bool _showResume;
    [ObservableProperty] private bool _showRetry;
    [ObservableProperty] private bool _showTurnOff;

    public void Refresh()
    {
        var settings = _settings.Current;
        var decision = _protection.Decision;
        var status = _protection.Status;
        var suite = decision?.Mode == EffectiveProtectionMode.Suite;

        ModeText = decision is null ? Strings.Get("ProtChecking") : Strings.Get(suite ? "ProtModeSuite" : "ProtModeComplement");
        ReasonText = decision?.Describe() ?? "";
        AntivirusText = DescribeAntivirus(status, _isMacOS);

        var enabled = settings.RealTime.Enabled;
        var state = _protection.RealTimeState;
        var paused = _protection.RealTimePausedUntil;
        (RealTimeText, RealTimeKind) = (enabled, state, paused) switch
        {
            (false, _, _) => (Strings.Get("RealTimeStateOff"), "warning"),
            (_, RealTimeState.Error, _) => (_protection.RealTimeReason is { Length: > 0 } reason
                ? Strings.Get("RealTimeStateError") + ": " + reason
                : Strings.Get("RealTimeStateError"), "error"),
            (_, _, { } until) => (Strings.Format("RealTimePausedUntil", until.ToLocalTime().ToString("HH:mm", CultureInfo.InvariantCulture)), "warning"),
            (_, RealTimeState.Active, _) => (Strings.Get("RealTimeStateActive"), "success"),
            _ => (Strings.Get("RealTimeStateStarting"), "warning"),
        };

        var watched = enabled && state == RealTimeState.Active ? _protection.WatchedFolders : [];
        WatchingText = watched.Count == 0 ? "" : Strings.Format("ProtWatching", string.Join(", ", watched.Select(FolderName)));
        WatchingDetail = string.Join(Environment.NewLine, watched);

        ShowTurnOn = !enabled;
        ShowRetry = enabled && state == RealTimeState.Error;
        ShowResume = enabled && paused is not null;
        ShowPause = enabled && paused is null && state == RealTimeState.Active;
        ShowTurnOff = enabled;

        AntivirusLost = _protection.AntivirusLost;
        var products = status?.Products.Where(p => !p.IsProtecting).Select(p => p.Name).ToList() ?? [];
        LostText = Strings.Format("ProtectionLostText", products.Count > 0 ? string.Join(", ", products) : Strings.Get("ProtAntivirus"));

        LimitsText = suite || decision is null
            ? Strings.Get("ProtLimitsSuite")
            : Strings.Format("ProtLimitsComplement", decision.ProductName ?? Strings.Get("ProtAntivirus"));

        var lines = new List<string>();
        lines.AddRange(watched);
        if (_protection.MissingFolders.Count > 0)
            lines.Add(Strings.Format("AdvRealTimeMissing", string.Join(", ", _protection.MissingFolders)));
        if (enabled)
        {
            var c = _protection.RealTimeCounters;
            lines.Add(Strings.Format("AdvRealTimeCounters", c.Scanned, c.Threats, c.Skipped, c.Errors, _protection.RealTimeQueueLength));
        }
        if (status is { Source.Length: > 0 })
            lines.Add(Strings.Format("AdvDetectionSource", status.Source + (status.Error is { Length: > 0 } err ? " (" + err + ")" : "")));
        AdvancedText = string.Join(Environment.NewLine, lines);

        Kind = AntivirusLost || RealTimeKind == "error" ? "error"
            : decision is null ? "info"
            : RealTimeKind == "success" ? "success" : "warning";
    }

    /// <summary>"Microsoft Defender Antivirus (activo)", varios separados por coma, o "ninguno activo".</summary>
    public static string DescribeAntivirus(ProtectionStatus? status, bool isMacOS)
    {
        if (isMacOS)
            return Strings.Get("ProtAntivirusMac");
        if (status is null)
            return Strings.Get("ProtChecking");
        if (status.Products.Count == 0)
            return Strings.Get("ProtAntivirusNone");
        return string.Join(", ", status.Products.Select(p =>
            Strings.Format(p.IsProtecting ? "ProtAntivirusActive" : "ProtAntivirusOff", p.Name)));
    }

    /// <summary>Nombre visible de la carpeta ("Downloads"); la ruta completa va en la descripción emergente.</summary>
    private static string FolderName(string path)
    {
        var name = Path.GetFileName(path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar));
        return string.IsNullOrEmpty(name) ? path : name;
    }

    [RelayCommand]
    private void TurnOn() => _settings.Update(s => s with { RealTime = s.RealTime with { Enabled = true } });

    [RelayCommand]
    private void TurnOff() => _settings.Update(s => s with { RealTime = s.RealTime with { Enabled = false } });

    [RelayCommand]
    private void Pause()
    {
        _protection.PauseRealTime(TimeSpan.FromHours(1));
        Refresh();
    }

    [RelayCommand]
    private void Resume()
    {
        _protection.ResumeRealTime();
        Refresh();
    }

    [RelayCommand]
    private Task RetryAsync() => _protection.RetryRealTimeAsync();

    [RelayCommand]
    private void Configure() => OpenSettings?.Invoke();
}
