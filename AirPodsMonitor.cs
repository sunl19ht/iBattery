using Windows.Devices.Bluetooth.Advertisement;
using Windows.Storage.Streams;

namespace BatteryCard;

internal sealed class AirPodsMonitor : IDisposable
{
    private readonly object gate = new();
    private readonly Dictionary<string, BatteryReading> readings = new();
    private BluetoothLEAdvertisementWatcher? watcher;
    private ulong address;
    private DateTimeOffset lastSeen;
    private DateTimeOffset retryAt;
    private short signal;
    private string? stopReason;

    public void EnsureStarted(DateTimeOffset now, bool force = false)
    {
        if (watcher?.Status is BluetoothLEAdvertisementWatcherStatus.Started or BluetoothLEAdvertisementWatcherStatus.Stopping)
            return;
        if (!force && now < retryAt) return;
        retryAt = now.AddSeconds(12);
        Stop();
        try
        {
            var next = new BluetoothLEAdvertisementWatcher { ScanningMode = BluetoothLEScanningMode.Passive };
            next.Received += Receive;
            next.Stopped += Stopped;
            lock (gate)
            {
                watcher = next;
                stopReason = null;
            }
            next.Start();
        }
        catch (Exception ex) when (ex is System.Runtime.InteropServices.COMException or InvalidOperationException or UnauthorizedAccessException)
        {
            lock (gate) stopReason = "无法启动蓝牙扫描，请检查 Windows 蓝牙设置";
        }
    }

    private void Receive(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementReceivedEventArgs args)
    {
        if (args.RawSignalStrengthInDBm < -80) return;
        try
        {
            foreach (var manufacturer in args.Advertisement.GetManufacturerDataByCompanyId(0x004C))
            {
                if (manufacturer.Data.Length < 27) continue;
                using var reader = DataReader.FromBuffer(manufacturer.Data);
                var data = new byte[manufacturer.Data.Length];
                reader.ReadBytes(data);
                if (AirPodsPacket.Decode(data) is not { } packet) continue;
                lock (gate)
                {
                    if (sender != watcher || args.Timestamp < lastSeen) return;
                    if (address != args.BluetoothAddress)
                    {
                        if (args.Timestamp - lastSeen < TimeSpan.FromSeconds(12) && args.RawSignalStrengthInDBm < signal + 8)
                            return;
                        address = args.BluetoothAddress;
                        readings.Clear();
                    }
                    lastSeen = args.Timestamp;
                    signal = args.RawSignalStrengthInDBm;
                    Update("left", packet.Single ? packet.Name : "左耳", packet.Name, "buds", packet.Left);
                    Update("right", "右耳", packet.Name, "buds", packet.Right);
                    Update("case", "充电盒", packet.Name, "case", packet.Case);
                }
            }
        }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    private void Update(string id, string name, string model, string kind, PodBattery? value)
    {
        if (value is { } battery)
            readings[id] = new(id, name, kind, battery.Percent, battery.Charging, lastSeen, Model: model);
    }

    public (BatteryReading[] Readings, string? Error) Snapshot()
    {
        lock (gate)
            return (readings.Values.ToArray(), stopReason);
    }

    private void Stopped(BluetoothLEAdvertisementWatcher sender, BluetoothLEAdvertisementWatcherStoppedEventArgs args)
    {
        lock (gate)
        {
            if (sender == watcher) stopReason = "蓝牙扫描已停止，请检查蓝牙开关";
        }
    }

    private void Stop()
    {
        BluetoothLEAdvertisementWatcher? old;
        lock (gate)
        {
            old = watcher;
            watcher = null;
        }
        if (old is null) return;
        old.Received -= Receive;
        old.Stopped -= Stopped;
        try { old.Stop(); }
        catch (System.Runtime.InteropServices.COMException) { }
    }

    public void Dispose() => Stop();
}
