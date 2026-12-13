namespace BatteryCard;

internal readonly record struct PodBattery(int Percent, bool Charging);

internal sealed record AirPodsPacket(string Name, bool Single, PodBattery? Left, PodBattery? Right, PodBattery? Case)
{
    public static AirPodsPacket? Decode(ReadOnlySpan<byte> data)
    {
        if (data.Length < 27 || data[0] != 0x07 || data[1] != 25 || data[2] != 0x01)
            return null;

        var model = (data[3] << 8) | data[4];
        var name = model switch
        {
            0x0220 => "AirPods 1",
            0x0F20 => "AirPods 2",
            0x1320 => "AirPods 3",
            0x1920 => "AirPods 4",
            0x1B20 => "AirPods 4 (ANC)",
            0x0E20 => "AirPods Pro",
            0x1420 => "AirPods Pro 2",
            0x2420 => "AirPods Pro 2 (USB-C)",
            0x2720 => "AirPods Pro 3",
            0x0A20 or 0x1F20 => "AirPods Max",
            _ => null
        };
        if (name is null) return null;

        var high = ReadBattery(data[6] >> 4, (data[7] & 0x20) != 0);
        var low = ReadBattery(data[6] & 0x0F, (data[7] & 0x10) != 0);
        if (model is 0x0A20 or 0x1F20)
            return low is null ? null : new(name, true, low, null, null);

        // Paired-mode advertisements order the earbud fields by the advertising bud.
        var highIsLeft = (data[5] & 0x20) == 0;
        var box = ReadBattery(data[7] & 0x0F, (data[7] & 0x40) != 0);
        if (high is null && low is null && box is null) return null;
        return new(name, false, highIsLeft ? high : low, highIsLeft ? low : high, box);
    }

    private static PodBattery? ReadBattery(int nibble, bool charging) =>
        nibble <= 10 ? new(nibble * 10, charging) : null;
}
