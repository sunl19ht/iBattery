using System.Diagnostics;
using System.Windows;
using System.Windows.Media;

namespace BatteryCard;

internal sealed class SpringValue(double initial, Action<double> present, double response = 0.34)
{
    private long lastFrame;
    private double velocity;
    public double Value { get; private set; } = initial;
    public double Target { get; private set; } = initial;
    public bool IsMoving { get; private set; }

    public void MoveTo(double target)
    {
        Target = target;
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast)
        {
            Stop();
            present(Value = Target);
            return;
        }
        if (IsMoving || Value == Target) return;
        IsMoving = true;
        lastFrame = Stopwatch.GetTimestamp();
        CompositionTarget.Rendering += Render;
    }

    public void Stop()
    {
        CompositionTarget.Rendering -= Render;
        IsMoving = false;
        velocity = 0;
    }

    private void Render(object? sender, EventArgs args)
    {
        var frame = Stopwatch.GetTimestamp();
        var elapsed = Stopwatch.GetElapsedTime(lastFrame, frame).TotalSeconds;
        lastFrame = frame;
        var (value, speed) = Advance(Value, velocity, Target, response, elapsed);
        Value = value;
        velocity = speed;
        if (!SystemParameters.ClientAreaAnimation || SystemParameters.HighContrast ||
            (Math.Abs(Value - Target) < 0.001 && Math.Abs(velocity) < 0.02))
        {
            Value = Target;
            Stop();
        }
        present(Value);
    }

    // Exact solution for a critically damped spring; a new target preserves position and velocity.
    internal static (double Value, double Velocity) Advance(double value, double velocity,
        double target, double response, double seconds)
    {
        var frequency = 2 * Math.PI / response;
        var error = value - target;
        var drift = velocity + frequency * error;
        var decay = Math.Exp(-frequency * seconds);
        return (target + (error + drift * seconds) * decay,
            (velocity - frequency * drift * seconds) * decay);
    }
}
