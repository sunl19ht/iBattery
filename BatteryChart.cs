using System.Windows;
using System.Windows.Media;

namespace BatteryCard;

internal sealed record BatterySample(DateTimeOffset Time, int? Percent);

public sealed class BatteryChart : FrameworkElement
{
    public static readonly DependencyProperty GridBrushProperty = DependencyProperty.Register(nameof(GridBrush),
        typeof(Brush), typeof(BatteryChart), new FrameworkPropertyMetadata(Brushes.Gainsboro, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty LineBrushProperty = DependencyProperty.Register(nameof(LineBrush),
        typeof(Brush), typeof(BatteryChart), new FrameworkPropertyMetadata(Brushes.RoyalBlue, FrameworkPropertyMetadataOptions.AffectsRender));
    public Brush GridBrush { get => (Brush)GetValue(GridBrushProperty); set => SetValue(GridBrushProperty, value); }
    public Brush LineBrush { get => (Brush)GetValue(LineBrushProperty); set => SetValue(LineBrushProperty, value); }
    private static readonly TimeSpan ChartWindow = TimeSpan.FromHours(24);
    private static readonly TimeSpan MaximumGap = TimeSpan.FromMinutes(8);
    private BatterySample[] samples = [];
    private DateTimeOffset end;

    internal void SetData(IEnumerable<BatterySample> data, DateTimeOffset now)
    {
        end = now;
        samples = data.Where(sample => sample.Time >= end - ChartWindow && sample.Time <= end)
            .OrderBy(sample => sample.Time).ToArray();
        InvalidateVisual();
    }

    protected override void OnRender(DrawingContext context)
    {
        base.OnRender(context);
        var right = Math.Max(2, ActualWidth - 2);
        var bottom = Math.Max(2, ActualHeight - 2);
        var gridPen = new Pen(GridBrush, 1);
        var linePen = new Pen(LineBrush, 2) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round };
        for (var gridline = 0; gridline <= 2; gridline++)
        {
            var y = 2 + (bottom - 2) * gridline / 2;
            context.DrawLine(gridPen, new Point(2, y), new Point(right, y));
        }

        Point? previous = null;
        var last = DateTimeOffset.MinValue;
        foreach (var sample in samples)
        {
            if (sample.Percent is not (>= 0 and <= 100))
            {
                previous = null;
                continue;
            }
            var x = 1 - (end - sample.Time) / ChartWindow;
            var y = 1 - sample.Percent.Value / 100d;
            var current = new Point(2 + (right - 2) * x, 2 + (bottom - 2) * y);
            if (previous is { } before && sample.Time - last <= MaximumGap)
                context.DrawLine(linePen, before, current);
            context.DrawEllipse(LineBrush, null, current, 1.25, 1.25);
            previous = current;
            last = sample.Time;
        }
    }

}
