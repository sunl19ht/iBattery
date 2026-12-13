using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;

namespace BatteryCard;

public sealed class BatteryMeter : UserControl
{
    public static readonly DependencyProperty LevelProperty = DependencyProperty.Register(
        nameof(Level), typeof(double), typeof(BatteryMeter),
        new PropertyMetadata(0d, (element, _) => ((BatteryMeter)element).UpdateLevel()));

    private readonly ScaleTransform fill = new(0, 1);
    private readonly SpringValue spring;

    public BatteryMeter()
    {
        spring = new SpringValue(0, value => fill.ScaleX = Math.Clamp(value, 0, 1));
        var bar = new Border { CornerRadius = new(2), RenderTransform = fill };
        bar.SetBinding(Border.BackgroundProperty, new Binding(nameof(Foreground)) { Source = this });
        var track = new Border { CornerRadius = new(2), Child = bar };
        track.SetResourceReference(Border.BackgroundProperty, "MeterTrack");
        Content = track;
        IsHitTestVisible = false;
        Loaded += (_, _) => UpdateLevel();
        Unloaded += (_, _) => spring.Stop();
    }

    public double Level
    {
        get => (double)GetValue(LevelProperty);
        set => SetValue(LevelProperty, value);
    }

    private void UpdateLevel()
    {
        if (IsLoaded) spring.MoveTo(Math.Clamp(Level, 0, 1));
    }
}
