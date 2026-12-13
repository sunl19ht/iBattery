using System.ComponentModel;
using System.Windows;
using System.Windows.Media;
using Windows.UI.ViewManagement;

namespace BatteryCard;

internal sealed class Appearance : IDisposable
{
    private readonly UISettings settings = new();
    private readonly Application app;
    private static readonly (string Key, uint Light, uint Dark)[] Palette =
    [
        ("TextColor", 0xFF151820, 0xFFF0F3FA),
        ("MutedColor", 0xFF525C6D, 0xFFB4BDCF),
        ("AccentColor", 0xFF254FC7, 0xFFACC1FF),
        ("AccentFill", 0xFF284DD1, 0xFF5477E6),
        ("AccentText", 0xFFFFFFFF, 0xFF0E152B),
        ("OutlineColor", 0xFFD9DEE9, 0xFF3D4659),
        ("CardFill", 0xFFEEF1F8, 0xFF1A202D),
        ("CardEdge", 0xFFFDFEFF, 0xFF475066),
        ("ListFill", 0xFFFAFBFF, 0xFF252D3C),
        ("Separator", 0xFFE1E6F0, 0xFF3C465C),
        ("SymbolFill", 0xFFE2EAFE, 0xFF38486B),
        ("ButtonFill", 0xFFE3E9F5, 0xFF333D53),
        ("HoverFill", 0xFFEDF2FF, 0xFF313D54),
        ("PressedFill", 0xFFDCE6FF, 0xFF435780),
        ("DetailFill", 0xFFE5EBF8, 0xFF273349),
        ("MeterTrack", 0xFFD8E0EF, 0xFF4C596F),
        ("BatteryNormal", 0xFF435D9B, 0xFFACC1FF),
        ("BatteryCharging", 0xFF137150, 0xFF85D6AC),
        ("BatteryLow", 0xFFAA3A43, 0xFFFFA6AB),
        ("DangerColor", 0xFFA33641, 0xFFFFA6AB)
    ];

    public Appearance(Application app)
    {
        this.app = app;
        Apply();
        settings.ColorValuesChanged += Changed;
        settings.AdvancedEffectsEnabledChanged += Changed;
        settings.TextScaleFactorChanged += Changed;
        SystemParameters.StaticPropertyChanged += SystemChanged;
    }

    private void Changed(UISettings sender, object args) => Schedule();
    private void SystemChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(SystemParameters.HighContrast) or nameof(SystemParameters.WorkArea))
            Schedule();
    }

    private void Schedule()
    {
        if (!app.Dispatcher.HasShutdownStarted) app.Dispatcher.BeginInvoke(Apply);
    }

    private void Apply()
    {
        var background = settings.GetColorValue(UIColorType.Background);
        var dark = background.R * 299 + background.G * 587 + background.B * 114 < 128000;
        var contrast = SystemParameters.HighContrast;
        foreach (var (key, light, night) in Palette)
            app.Resources[key] = Brush(contrast ? HighContrastColor(key) : FromHex(dark ? night : light));
        var chrome = contrast ? SystemColors.WindowColor : FromHex(dark ? 0xFF1A202D : 0xFFEEF1F8);
        var translucent = !contrast && settings.AdvancedEffectsEnabled;
        chrome.A = translucent ? (byte)225 : (byte)255;
        app.Resources["ChromeFill"] = Brush(chrome);
        app.Resources["Translucency"] = translucent ? Visibility.Visible : Visibility.Collapsed;
        app.Resources["TopFade"] = translucent ? Fade(chrome, false) : Brushes.Transparent;
        app.Resources["BottomFade"] = translucent ? Fade(chrome, true) : Brushes.Transparent;
        app.Resources["ShadowOpacity"] = contrast ? 0d : dark ? 0.44 : 0.25;
        var workArea = SystemParameters.WorkArea;
        var textScale = Math.Clamp(settings.TextScaleFactor, 1,
            Math.Max(1, Math.Min((workArea.Width - 24) / 360, (workArea.Height - 24) / 430)));
        app.Resources["InterfaceScale"] = textScale;
        app.Resources["CardWidth"] = Math.Min(416 * textScale, workArea.Width);
        app.Resources["DialogWidth"] = Math.Min(420 * textScale, workArea.Width);
        app.Resources["MaxCardHeight"] = Math.Min(660 * textScale, Math.Max(360, workArea.Height - 24));
    }

    private static Color HighContrastColor(string key) => key switch
    {
        "TextColor" or "MutedColor" or "OutlineColor" or "CardEdge" or "Separator" or "BatteryCharging"
            or "BatteryLow" or "BatteryNormal" or "DangerColor" => SystemColors.WindowTextColor,
        "AccentColor" => SystemColors.HotTrackColor,
        "AccentFill" => SystemColors.HighlightColor,
        "AccentText" => SystemColors.HighlightTextColor,
        "HoverFill" or "PressedFill" or "ButtonFill" or "MeterTrack" => SystemColors.ControlColor,
        _ => SystemColors.WindowColor
    };

    private static Color FromHex(uint value) => Color.FromArgb((byte)(value >> 24), (byte)(value >> 16),
        (byte)(value >> 8), (byte)value);

    private static SolidColorBrush Brush(Color color)
    {
        var result = new SolidColorBrush(color);
        result.Freeze();
        return result;
    }

    private static LinearGradientBrush Fade(Color color, bool reverse)
    {
        var clear = Color.FromArgb(0, color.R, color.G, color.B);
        var result = new LinearGradientBrush(reverse ? clear : color, reverse ? color : clear, 90);
        result.Freeze();
        return result;
    }

    public void Dispose()
    {
        settings.ColorValuesChanged -= Changed;
        settings.AdvancedEffectsEnabledChanged -= Changed;
        settings.TextScaleFactorChanged -= Changed;
        SystemParameters.StaticPropertyChanged -= SystemChanged;
    }
}
