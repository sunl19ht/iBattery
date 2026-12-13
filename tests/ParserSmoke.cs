using BatteryCard;

static void Check(bool result, string name)
{
    if (!result) throw new Exception($"AirPods parser failed: {name}");
}

var packet = new byte[27];
packet[0] = 7;
packet[1] = 25;
packet[2] = 1;
packet[3] = 0x24;
packet[4] = 0x20;
packet[6] = 0xA0;
packet[7] = 0x65;

var parsed = AirPodsPacket.Decode(packet);
Check(parsed is { Name: "AirPods Pro 2 (USB-C)", Single: false }, "model");
Check(parsed?.Left == new PodBattery(100, true), "left level/charging");
Check(parsed?.Right == new PodBattery(0, false), "zero level");
Check(parsed?.Case == new PodBattery(50, true), "case level/charging");

packet[5] = 0x20;
packet[6] = 0x9F;
packet[7] = 0x2F;
var reversed = AirPodsPacket.Decode(packet);
Check(reversed is { Left: null, Case: null }, "missing components");
Check(reversed?.Right == new PodBattery(90, true), "reversed order and charging");

packet[6] = 0xFF;
Check(AirPodsPacket.Decode(packet) is null, "missing all components");
Check(AirPodsPacket.Decode(packet.AsSpan(0, 25)) is null, "truncated packet");
packet[3] = 0x0A;
packet[6] = 0xF4;
packet[7] = 0x1F;
Check(AirPodsPacket.Decode(packet) is { Single: true, Left: { Percent: 40, Charging: true } }, "AirPods Max");
packet[2] = 0;
Check(AirPodsPacket.Decode(packet) is null, "exclude pairing mode payload");
Console.WriteLine("AirPods parser smoke passed (10 checks)");
