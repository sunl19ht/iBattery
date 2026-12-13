using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Media;

namespace BatteryCard;

internal static class Motion
{
    private static readonly ConditionalWeakTable<FrameworkElement, SpringValue> Reveals = new();

    public static void Appear(FrameworkElement element, double offset)
    {
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast) return;
        Reveals.GetValue(element, key =>
        {
            var shift = new TranslateTransform(0, offset);
            key.RenderTransform = shift;
            key.Opacity = 0.86;
            var spring = new SpringValue(0, value =>
            {
                shift.Y = offset * (1 - value);
                key.Opacity = 0.86 + 0.14 * value;
            });
            key.Unloaded += (_, _) => spring.Stop();
            return spring;
        }).MoveTo(1);
    }
}
