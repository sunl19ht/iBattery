using System.ComponentModel;
using System.Windows;
using System.Windows.Media;

namespace BatteryCard;

internal sealed record BatteryReading(string Id, string Name, string Kind, int? Percent, bool? Charging,
    DateTimeOffset? ObservedAt = null, bool IsLastSeen = false, string? Model = null,
    string? Availability = null, bool CanPlaySound = false);

internal sealed class BatteryTile(BatteryRow state) : INotifyPropertyChanged
{
    public string Id => State.Id;
    public BatteryRow State { get; private set; } = state;

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(BatteryRow next)
    {
        if (State == next) return;
        State = next;
        PropertyChanged?.Invoke(this, new(nameof(State)));
    }
}

internal sealed record BatteryRow(string Id, string Name, ImageSource Artwork, bool IsBluetooth, bool IsAirPods,
    string Model, string Value, string Tone, string BatteryDescription, Visibility ChargingIndicator, bool ShowDivider = true)
{
    public string AccessibleName => string.IsNullOrEmpty(Model)
        ? $"{Name}，{BatteryDescription}" : $"{Name}，{Model}，{BatteryDescription}";

    public static BatteryRow From(BatteryReading reading, DateTimeOffset now, bool bluetooth)
    {
        var model = string.IsNullOrWhiteSpace(reading.Model) ? FamilyName(reading.Kind) : reading.Model.Trim();
        var subtitle = reading.Name.Equals(model, StringComparison.OrdinalIgnoreCase) ? "" : model;
        var image = DeviceArtwork.For(reading);
        var isAirPods = bluetooth || reading.Kind == "airpods";
        if (reading.Percent is not int percent)
            return new(reading.Id, reading.Name, image, bluetooth, isAirPods, subtitle, "—", "Muted",
                "暂未获取电量", Visibility.Collapsed);

        var age = reading.ObservedAt is { } observed ? now - observed : TimeSpan.Zero;
        var stale = reading.IsLastSeen || age > (bluetooth ? TimeSpan.FromMinutes(1) : TimeSpan.FromMinutes(12));
        var charging = !stale && reading.Charging is true;
        var tone = stale ? "Muted" : charging ? "Charging" : percent <= 20 ? "Low" : "Normal";
        var value = $"{(bluetooth ? "≈" : "")}{percent}%";
        var description = stale ? $"{value}，上次读取" : charging ? $"{value}，充电中" : value;
        return new(reading.Id, reading.Name, image, bluetooth, isAirPods, subtitle, value, tone,
            description, charging ? Visibility.Visible : Visibility.Collapsed);
    }

    private static string FamilyName(string kind) => kind switch
    {
        "phone" => "iPhone",
        "tablet" => "iPad",
        "mac" => "Mac",
        "watch" => "Apple Watch",
        _ => "AirPods"
    };
}
