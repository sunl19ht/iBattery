using System.ComponentModel;
using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;

namespace BatteryCard;

internal sealed partial class DeviceDetails : UserControl
{
    private readonly Func<string, Task<CloudReply>> run;
    private readonly bool bluetooth;
    private BatteryReading? displayed;
    private bool displayedStale;
    private DeviceLocation? location;
    private bool busy;

    public DeviceDetails(BatteryReading reading, IReadOnlyList<BatterySample> samples, Func<string, Task<CloudReply>> run,
        bool bluetooth, bool demo)
    {
        this.run = run;
        this.bluetooth = bluetooth;
        InitializeComponent();
        Trend.Visibility = bluetooth ? Visibility.Collapsed : Visibility.Visible;
        Actions.Visibility = bluetooth || demo ? Visibility.Collapsed : Visibility.Visible;
        if (reading.Kind == "airpods")
        {
            SoundButton.Content = "耳机响铃";
            if (!demo) AirPodsNote.Visibility = Visibility.Visible;
        }
        UpdateReading(reading, samples);
    }

    public void UpdateReading(BatteryReading reading, IReadOnlyList<BatterySample> samples)
    {
        var now = DateTimeOffset.Now;
        var stale = reading.IsLastSeen || bluetooth && reading.ObservedAt is { } last &&
            now - last > TimeSpan.FromMinutes(1);
        if (displayed == reading && displayedStale == stale) return;
        displayed = reading;
        displayedStale = stale;
        var availability = reading.Availability switch
        {
            "online" => "Apple 报告在线",
            "offline" => "Apple 报告离线",
            _ => "连接状态未知"
        };
        DeviceInfo.Text = bluetooth ? "蓝牙 · 估算电量" : $"iCloud · {availability}";
        BatteryNote.Text = reading.ObservedAt is { } observed
            ? $"{(stale ? "上次读取" : "本机读取")} · {observed.LocalDateTime:M月d日 HH:mm:ss}"
            : bluetooth ? "等待读取电量" : "Apple 未返回电量";
        SoundButton.IsEnabled = reading.CanPlaySound;
        if (bluetooth) return;
        var hasHistory = samples.Any(sample => sample.Time >= now.AddHours(-24) && sample.Time <= now &&
            sample.Percent is >= 0 and <= 100);
        EmptyHistory.Visibility = hasHistory ? Visibility.Collapsed : Visibility.Visible;
        HistoryPlot.Visibility = hasHistory ? Visibility.Visible : Visibility.Collapsed;
        HistoryChart.SetData(samples, now);
    }

    private async void ActionClick(object sender, RoutedEventArgs args)
    {
        if (busy || sender is not Button { Tag: string command }) return;
        busy = true;
        Actions.IsEnabled = false;
        if (command == "locate")
        {
            location = null;
            MapButton.Visibility = Visibility.Collapsed;
        }
        ShowMessage(command == "locate" ? "正在向 Apple 查询位置…" : "正在发送播放声音请求…");
        var reply = await run(command);
        busy = false;
        Actions.IsEnabled = true;

        if (reply is { Status: "ok", Location: { } point })
        {
            location = point;
            var timestamp = point.TimestampMs is long milliseconds
                ? DateTimeOffset.FromUnixTimeMilliseconds(milliseconds).LocalDateTime.ToString("M月d日 HH:mm")
                : "时间未知";
            ShowMessage($"{(point.IsOld ? "历史位置" : "Apple 返回的位置")} · {timestamp}");
            MapButton.Visibility = Visibility.Visible;
            return;
        }

        ShowMessage(reply.Status switch
        {
            "ok" => "Apple 已收到播放请求。设备离线时，可能在下次联网后播放。",
            "location_unavailable" => "Apple 暂未返回位置，可稍后重试。",
            "sound_unavailable" => "这台设备当前无法播放声音。",
            "device_unavailable" => "Apple 暂未返回这台设备。",
            "busy" => "正在同步 iCloud，请稍后重试。",
            "signed_out" or "needs_login" => "请先在 iCloud 设置里重新登录。",
            "timeout" when command == "sound" => "请求超时，Apple 可能已收到。请稍等再试。",
            _ => MainWindow.CloudStatusText(reply.Status)
        });
    }

    private void ShowMessage(string text)
    {
        ActionMessage.Text = text;
        ActionMessage.Visibility = Visibility.Visible;
    }

    private void MapClick(object sender, RoutedEventArgs args)
    {
        if (location is not { } point) return;
        var url = FormattableString.Invariant($"https://maps.apple.com/place?coordinate={point.Latitude:F6},{point.Longitude:F6}");
        try { Process.Start(new ProcessStartInfo(url) { UseShellExecute = true }); }
        catch (Win32Exception) { ShowMessage("无法打开 Apple 地图，可检查默认浏览器。"); }
    }
}
