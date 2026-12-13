using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace BatteryCard;

public sealed class DeviceExpander : Expander
{
    private readonly SpringValue spring;
    private readonly TranslateTransform shift = new();
    private readonly ScaleTransform scale = new();
    private readonly RectangleGeometry revealClip = new();
    private FrameworkElement? details;
    internal Action? FlowChanged { get; set; }

    public DeviceExpander()
    {
        spring = new SpringValue(0, ShowFrame, 0.32);
        Unloaded += (_, _) =>
        {
            spring.Stop();
            FlowChanged = null;
        };
    }

    internal double FlowOffset => details is { Visibility: Visibility.Visible }
        ? -details.ActualHeight * (1 - Math.Clamp(spring.Value, 0, 1)) : 0;

    public override void OnApplyTemplate()
    {
        if (details is not null) details.SizeChanged -= DetailSizeChanged;
        base.OnApplyTemplate();
        details = GetTemplateChild("DetailHost") as FrameworkElement;
        if (details is null) return;
        var transform = new TransformGroup();
        transform.Children.Add(scale);
        transform.Children.Add(shift);
        details.RenderTransform = transform;
        details.RenderTransformOrigin = new Point(0.5, 0);
        details.Clip = revealClip;
        details.SizeChanged += DetailSizeChanged;
        if (Content is not null) ShowFrame(spring.Value);
    }

    private void DetailSizeChanged(object sender, SizeChangedEventArgs args) => ShowFrame(spring.Value);

    internal void SetDetailsOpen(bool open)
    {
        ApplyTemplate();
        if (details is null) return;
        if (open) details.Visibility = Visibility.Visible;
        details.IsHitTestVisible = open;
        details.IsEnabled = open;
        spring.MoveTo(open ? 1 : 0);
        ShowFrame(spring.Value);
    }

    private void ShowFrame(double value)
    {
        if (details is null) return;
        var progress = Math.Clamp(value, 0, 1);
        details.Opacity = progress;
        scale.ScaleY = 0.97 + progress * 0.03;
        shift.Y = -5 * (1 - progress);
        revealClip.Rect = new Rect(0, 0, details.ActualWidth, details.ActualHeight * progress);
        if (!IsExpanded && !spring.IsMoving && progress == 0)
        {
            details.Visibility = Visibility.Collapsed;
            Content = null;
        }
        FlowChanged?.Invoke();
    }
}
