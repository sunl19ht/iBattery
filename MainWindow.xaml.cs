using System.Collections.ObjectModel;
using System.IO;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Rectangle = System.Windows.Shapes.Rectangle;
using System.Windows.Threading;

namespace BatteryCard;

public partial class MainWindow : Window
{
    private const int CloudPollSeconds = 30;
    private static readonly string DataPath = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "BatteryCard");
    private static readonly string CachePath = Path.Combine(DataPath, "readings.json");
    private static readonly string PositionPath = Path.Combine(DataPath, "position.json");
    private static readonly string SessionPath = Path.Combine(DataPath, "icloud.dat");
    private static readonly string HistoryPath = Path.Combine(DataPath, "battery-history.json");
    private readonly CloudClient cloud = new(DataPath);
    private readonly AirPodsMonitor bluetooth = new();
    private readonly DispatcherTimer timer = new(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(1) };
    private readonly Dictionary<string, BatteryReading> cloudReadings = new();
    private BatteryReading[] nearbyReadings = [];
    private readonly Dictionary<string, List<BatterySample>> history = new();
    private readonly bool demo;
    private DesktopLayer? desktop;
    private DateTimeOffset nextPoll = DateTimeOffset.MaxValue;
    private readonly ObservableCollection<BatteryTile> cloudRows = [];
    private readonly ObservableCollection<BatteryTile> airPodsRows = [];
    private DeviceExpander? expandedDevice;
    private bool cloudBusy;
    private bool dialogOpen;
    private bool closing;
    private string cloudState = "signed_out";

    public MainWindow(bool demo)
    {
        this.demo = demo;
        InitializeComponent();
        CloudDeviceList.ItemsSource = cloudRows;
        AirPodsDeviceList.ItemsSource = airPodsRows;
        var area = SystemParameters.WorkArea;
        var position = demo ? null : Read<Position>(PositionPath);
        Left = position is not null && position.Left >= SystemParameters.VirtualScreenLeft &&
               position.Left + Width <= SystemParameters.VirtualScreenLeft + SystemParameters.VirtualScreenWidth
            ? position.Left : area.Right - Width - 12;
        Top = position is not null && position.Top >= SystemParameters.VirtualScreenTop &&
              position.Top + 52 <= SystemParameters.VirtualScreenTop + SystemParameters.VirtualScreenHeight
            ? position.Top : area.Top + 26;
        Loaded += LoadedWindow;
        Closing += (_, _) =>
        {
            closing = true;
            timer.Stop();
            desktop?.Dispose();
            cloud.Dispose();
            bluetooth.Dispose();
        };
        timer.Tick += (_, _) => Update();
    }

    private async void LoadedWindow(object sender, RoutedEventArgs args)
    {
        Loaded -= LoadedWindow;
        desktop = new DesktopLayer(new WindowInteropHelper(this).Handle);
        Motion.Appear(Card, 5);
        if (demo)
        {
            var now = DateTimeOffset.Now;
            var demoValues = new BatteryReading[]
            {
                new("phone", "日常 iPhone", "phone", 74, true, now, Model: "iPhone 16"),
                new("watch", "Apple Watch", "watch", 18, false, now, Model: "Apple Watch Series 7"),
                new("mac", "工作用 MacBook Air", "mac", 80, false, now, Model: "MacBook Air（13 英寸）"),
                new("cloud-airpods", "AirPods Pro", "airpods", null, null, Model: "AirPods Pro（第三代）"),
                new("left", "左耳", "buds", 100, true, now, Model: "AirPods Pro 2"),
                new("right", "右耳", "buds", 90, true, now, Model: "AirPods Pro 2"),
                new("case", "充电盒", "case", 50, false, now, Model: "AirPods Pro 2"),
            };
            nearbyReadings = demoValues.Where(item => item.Kind is "buds" or "case").ToArray();
            foreach (var reading in demoValues.Where(item => item.Kind is "phone" or "watch" or "mac" or "airpods"))
            {
                cloudReadings[reading.Id] = reading;
                if (reading.Percent is not int percent) continue;
                history[reading.Id] = Enumerable.Range(0, 80).Select(index => new BatterySample(
                    now.AddMinutes((index - 79) * 5),
                    index is >= 30 and <= 35 ? null : Math.Clamp(percent + (79 - index) / 3, 0, 100))).ToList();
            }
            SetRows(demoValues.Select(item => BatteryRow.From(item, now, item.Kind is "buds" or "case")).ToArray());
            ShowStatus(CloudStatus, "演示数据");
            CloudButton.IsEnabled = false;
            RefreshButton.IsEnabled = false;
            return;
        }

        if (File.Exists(SessionPath))
        {
            foreach (var (id, samples) in Read<Dictionary<string, List<BatterySample>>>(HistoryPath) ?? new())
                if (samples is not null)
                    history[id] = samples.Where(sample => sample.Time >= DateTimeOffset.Now.AddHours(-24)).ToList();
            foreach (var reading in Read<BatteryReading[]>(CachePath) ?? [])
            {
                // Earlier versions cached Find My's ambiguous zero as a measured Mac battery level.
                var cached = reading is { Kind: "mac", Percent: 0, Charging: null }
                    ? reading with { Percent = null, ObservedAt = null } : reading;
                cloudReadings[cached.Id] = cached with { IsLastSeen = true };
            }
        }
        Update();
        timer.Start();
        await RunCloudAsync("restore");
    }

    private void Update()
    {
        if (closing) return;
        var now = DateTimeOffset.Now;
        bluetooth.EnsureStarted(now);
        var (local, error) = bluetooth.Snapshot();
        nearbyReadings = local;
        ShowStatus(BluetoothStatus, error);
        var rows = cloudReadings.Values.OrderBy(row => row.Kind switch
            { "phone" => 0, "watch" => 1, "tablet" => 2, _ => 3 })
            .ThenBy(row => row.Name).Select(row => BatteryRow.From(row, now, false))
            .Concat(local.OrderBy(row => row.Id switch { "left" => 0, "right" => 1, _ => 2 })
                .Select(row => BatteryRow.From(row, now, true))).ToArray();
        SetRows(rows);
        UpdateExpandedDevice();
        if (!cloudBusy && !dialogOpen && now >= nextPoll)
            _ = RunCloudAsync("poll");
    }

    private void SetRows(BatteryRow[] rows)
    {
        UpdateSection(cloudRows, rows.Where(row => !row.IsAirPods).ToArray());
        UpdateSection(airPodsRows, rows.Where(row => row.IsAirPods).ToArray());
        CloudSection.Visibility = cloudRows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AirPodsSection.Visibility = airPodsRows.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        AirPodsSection.Margin = cloudRows.Count == 0 ? default : new Thickness(0, 14, 0, 0);
        EmptyMessage.Visibility = rows.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    private static void UpdateSection(ObservableCollection<BatteryTile> tiles, BatteryRow[] rows)
    {
        var present = rows.Select(row => row.Id).ToHashSet();
        for (var index = tiles.Count - 1; index >= 0; index--)
            if (!present.Contains(tiles[index].Id))
                tiles.RemoveAt(index);

        for (var index = 0; index < rows.Length; index++)
        {
            var row = index == 0 ? rows[index] with { ShowDivider = false } : rows[index];
            var tile = tiles.FirstOrDefault(existing => existing.Id == row.Id);
            if (tile is null)
                tiles.Insert(index, new BatteryTile(row));
            else
            {
                var currentIndex = tiles.IndexOf(tile);
                if (currentIndex != index) tiles.Move(currentIndex, index);
                tile.Update(row);
            }
        }
    }

    private void CardFrameSized(object sender, SizeChangedEventArgs args)
    {
        var frame = (FrameworkElement)sender;
        var clip = new RectangleGeometry(new Rect(args.NewSize), 26, 26);
        clip.Freeze();
        frame.Clip = clip;
    }

    private void DeviceScrollChanged(object sender, ScrollChangedEventArgs args)
    {
        if (TopScrollEdge is null || BottomScrollEdge is null) return;
        var view = (ScrollViewer)sender;
        TopScrollEdge.Opacity = SystemParameters.HighContrast ? 0 : Math.Clamp(view.VerticalOffset / 12, 0, 1);
        BottomScrollEdge.Opacity = SystemParameters.HighContrast ? 0 :
            Math.Clamp((view.ScrollableHeight - view.VerticalOffset) / 12, 0, 1);
        if (TopBackdrop is null || BottomBackdrop is null) return;
        TopBackdrop.Opacity = TopScrollEdge.Opacity;
        BottomBackdrop.Opacity = BottomScrollEdge.Opacity;
        if (args.ViewportHeightChange != 0 || args.ViewportWidthChange != 0) UpdateChromeBrushes();
    }

    private void ChromeSized(object sender, SizeChangedEventArgs args) => UpdateChromeBrushes();

    private void UpdateChromeBrushes()
    {
        if (TopBackdrop is null || BottomBackdrop is null) return;
        var width = DeviceScroll.ActualWidth;
        if (width <= 0) return;
        SetBackdrop(TopBackdrop, new Rect(0, 0, width, TopChrome.ActualHeight));
        SetBackdrop(BottomBackdrop, new Rect(0, Math.Max(0, DeviceScroll.ActualHeight - BottomChrome.ActualHeight),
            width, BottomChrome.ActualHeight));
    }

    private void SetBackdrop(Rectangle layer, Rect crop)
    {
        if (layer.Fill is not VisualBrush brush)
            layer.Fill = brush = new VisualBrush(DeviceScroll) { ViewboxUnits = BrushMappingMode.Absolute };
        brush.Viewbox = crop;
    }

    private async Task<CloudReply> RunCloudAsync(string command, string? email = null, string? password = null,
        string? code = null, bool mainland = false)
    {
        if (cloudBusy || closing) return new("busy");
        cloudBusy = true;
        RefreshButton.IsEnabled = false;
        CloudButton.IsEnabled = false;
        if (SystemParameters.ClientAreaAnimation)
            RefreshRotation.BeginAnimation(RotateTransform.AngleProperty,
                new DoubleAnimation(0, 360, TimeSpan.FromMilliseconds(1000)) { RepeatBehavior = RepeatBehavior.Forever });
        if (command == "restore" || cloudState == "authenticated") ShowStatus(CloudStatus, "正在读取 iCloud…");
        var reply = await cloud.RunAsync(command, email, password, code, mainland);
        cloudBusy = false;
        RefreshRotation.BeginAnimation(RotateTransform.AngleProperty, null);
        if (closing) return reply;
        var previousState = cloudState;
        cloudState = reply.Status;
        var now = DateTimeOffset.Now;
        nextPoll = reply.Status switch
        {
            "authenticated" => now,
            "ok" => now.AddSeconds(CloudPollSeconds),
            "rate_limited" => now.AddMinutes(10),
            "network" or "apple_error" or "timeout" when !dialogOpen => now.AddMinutes(10),
            _ => DateTimeOffset.MaxValue
        };
        if (reply.Status == "ok" && reply.Devices is { } devices)
            MergeCloud(devices, now);
        if (command == "logout" && reply.Status == "signed_out")
        {
            cloudReadings.Clear();
            history.Clear();
            try { File.Delete(HistoryPath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
            try { File.Delete(CachePath); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
        }
        if (reply.Status is not ("ok" or "authenticated") && command is "restore" or "poll")
            foreach (var id in cloudReadings.Keys.ToArray())
                cloudReadings[id] = cloudReadings[id] with { IsLastSeen = true };
        if (previousState != "ok" && reply.Status == "signed_out" && command == "restore")
            cloudReadings.Clear();
        ShowStatus(CloudStatus, reply.Status switch
        {
            "ok" when !cloudReadings.Values.Any(row => row.Percent.HasValue && !row.IsLastSeen) => "iCloud 暂未返回电量",
            "ok" or "signed_out" => null,
            _ => CloudStatusText(reply.Status)
        });
        CloudButton.Content = File.Exists(SessionPath) || reply.Status is "ok" or "authenticated" ? "iCloud 设置" : "连接 iCloud";
        CloudButton.IsEnabled = true;
        RefreshButton.IsEnabled = true;
        Update();
        return reply;
    }

    private static void ShowStatus(TextBlock line, string? text)
    {
        line.Text = text ?? "";
        line.Visibility = string.IsNullOrWhiteSpace(text) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void MergeCloud(BatteryReading[] devices, DateTimeOffset now)
    {
        var previous = new Dictionary<string, BatteryReading>(cloudReadings);
        cloudReadings.Clear();
        foreach (var reading in devices)
        {
            if (reading.Percent is >= 0 and <= 100)
                cloudReadings[reading.Id] = reading with { ObservedAt = now };
            else if (previous.TryGetValue(reading.Id, out var old) && old.Percent.HasValue)
                cloudReadings[reading.Id] = reading with
                    { Percent = old.Percent, Charging = old.Charging, ObservedAt = old.ObservedAt, IsLastSeen = true };
            else
                cloudReadings[reading.Id] = reading;
        }
        if (File.Exists(SessionPath))
        {
            Write(CachePath, cloudReadings.Values.ToArray());
            RecordHistory(devices, now);
        }
    }

    private void RecordHistory(BatteryReading[] devices, DateTimeOffset now)
    {
        var persistSnapshot = false;
        foreach (var (id, samples) in history.ToArray())
        {
            samples.RemoveAll(sample => sample.Time < now.AddHours(-24) || sample.Time > now);
            if (samples.Count == 0) history.Remove(id);
        }
        foreach (var device in devices)
        {
            if (!history.TryGetValue(device.Id, out var samples))
                history[device.Id] = samples = [];
            var sample = new BatterySample(now, device.Percent is >= 0 and <= 100 ? device.Percent : null);
            if (samples.Count > 0 && samples[^1].Time.ToUnixTimeSeconds() / 60 == now.ToUnixTimeSeconds() / 60)
                samples[^1] = sample;
            else
            {
                samples.Add(sample);
                persistSnapshot = true;
            }
        }
        if (persistSnapshot) Write(HistoryPath, history);
    }

    private async Task<CloudReply> RunActionAsync(string command, string? deviceId = null)
    {
        if (cloudBusy || closing) return new("busy");
        cloudBusy = true;
        try { return await cloud.RunAsync(command, deviceId: deviceId); }
        finally { cloudBusy = false; }
    }

    private BatteryReading? ReadingFor(BatteryTile tile) => tile.State.IsBluetooth
        ? nearbyReadings.FirstOrDefault(reading => reading.Id == tile.Id)
        : cloudReadings.GetValueOrDefault(tile.Id);

    private IReadOnlyList<BatterySample> SamplesFor(string id) =>
        history.TryGetValue(id, out var saved) ? saved : Array.Empty<BatterySample>();

    private void DeviceExpanded(object sender, RoutedEventArgs args)
    {
        if (sender is not DeviceExpander { DataContext: BatteryTile tile } expander) return;
        if (ReadingFor(tile) is not { } reading)
        {
            expander.IsExpanded = false;
            return;
        }
        if (expandedDevice is { } previous && previous != expander) previous.IsExpanded = false;
        expandedDevice = expander;
        if (expander.Content is not DeviceDetails)
            expander.Content = new DeviceDetails(reading, SamplesFor(tile.Id),
                command => RunActionAsync(command, reading.Id), tile.State.IsBluetooth, demo);
        expander.FlowChanged = ComposeDeviceFlow;
        expander.SetDetailsOpen(true);
        Dispatcher.BeginInvoke(DispatcherPriority.Loaded, () =>
        {
            if (expandedDevice != expander || !expander.IsLoaded) return;
            var origin = expander.TranslatePoint(new Point(0, 0), DeviceScroll).Y;
            var visibleBottom = DeviceScroll.ViewportHeight - BottomChrome.ActualHeight;
            if (origin + expander.ActualHeight > visibleBottom)
                DeviceScroll.ScrollToVerticalOffset(DeviceScroll.VerticalOffset +
                    Math.Min(origin - TopChrome.ActualHeight, origin + expander.ActualHeight - visibleBottom));
        });
    }

    private void DeviceCollapsed(object sender, RoutedEventArgs args)
    {
        if (sender is not DeviceExpander expander || expandedDevice != expander) return;
        expandedDevice = null;
        expander.SetDetailsOpen(false);
    }

    // Reserve the open panel's layout once. Following rows move via render transforms.
    private void ComposeDeviceFlow()
    {
        Offset(AirPodsSection, OffsetList(CloudDeviceList));
        OffsetList(AirPodsDeviceList);
    }

    private static double OffsetList(ItemsControl list)
    {
        var shift = 0d;
        for (var index = 0; index < list.Items.Count; index++)
        {
            if (list.ItemContainerGenerator.ContainerFromIndex(index) is not FrameworkElement item) continue;
            Offset(item, shift);
            if (VisualTreeHelper.GetChildrenCount(item) > 0 && VisualTreeHelper.GetChild(item, 0) is DeviceExpander row)
                shift += row.FlowOffset;
        }
        return shift;
    }

    private static void Offset(FrameworkElement element, double position)
    {
        if (element.RenderTransform is TranslateTransform transform)
            transform.Y = position;
        else if (position != 0)
            element.RenderTransform = new TranslateTransform(0, position);
    }

    private void UpdateExpandedDevice()
    {
        if (expandedDevice is not { DataContext: BatteryTile tile, Content: DeviceDetails details } expander) return;
        if (ReadingFor(tile) is { } reading && expander.IsLoaded)
            details.UpdateReading(reading, SamplesFor(tile.Id));
        else
            expander.IsExpanded = false;
    }

    private async void RefreshClick(object sender, RoutedEventArgs args)
    {
        bluetooth.EnsureStarted(DateTimeOffset.Now, force: true);
        if (cloudState == "rate_limited" && DateTimeOffset.Now < nextPoll) return;
        if (cloudState is "needs_login" or "signed_out" or "mfa" or "bad_code" or "new_code" or "code_unavailable")
        {
            CloudClick(sender, args);
            return;
        }
        await RunCloudAsync("poll");
    }

    private void CloudClick(object sender, RoutedEventArgs args)
    {
        if (cloudBusy || dialogOpen) return;
        ShowCardDialog(new CloudDialog(RunCloudAsync, () => RunActionAsync("storage"),
            cloudState, File.Exists(SessionPath)));
    }

    private void ShowCardDialog(Window dialog)
    {
        dialogOpen = true;
        if (desktop is not null) desktop.Paused = true;
        try
        {
            ModalScrim.Visibility = Visibility.Visible;
            dialog.Owner = this;
            dialog.ShowDialog();
        }
        finally
        {
            ModalScrim.Visibility = Visibility.Collapsed;
            dialogOpen = false;
            if (desktop is not null)
            {
                desktop.Paused = false;
                desktop.Check();
            }
        }
    }

    private void DragHeader(object sender, MouseButtonEventArgs args)
    {
        if (desktop is not null) desktop.Paused = true;
        try { DragMove(); }
        catch (InvalidOperationException) { return; }
        finally
        {
            if (desktop is not null)
            {
                desktop.Paused = false;
                desktop.Check();
            }
        }
        if (!demo) Write(PositionPath, new Position(Left, Top));
    }

    private void CloseClick(object sender, RoutedEventArgs args) => Close();

    private void MinimizeClick(object sender, RoutedEventArgs args)
    {
        if (desktop is not null) desktop.UserMinimized = true;
        WindowState = WindowState.Minimized;
    }

    internal static string CloudStatusText(string status) => status switch
    {
        "authenticated" => "iCloud 已连接 · 正在读取设备电量…",
        "ok" => $"iCloud 已连接 · 每 {CloudPollSeconds} 秒读取",
        "signed_out" => "iCloud 尚未连接",
        "mfa" => "查看受信任设备或短信上的 Apple 验证码",
        "bad_code" => "验证码未通过，请检查后重试",
        "new_code" => "验证请求已失效，请重新获取验证码",
        "code_unavailable" => "Apple 暂未发送验证码，可重试获取",
        "login_failed" => "Apple 登录失败，请检查账号、密码和地区",
        "needs_login" => "iCloud 会话已失效，请重新登录",
        "network" => "无法连接 Apple，请检查网络",
        "timeout" => "iCloud 请求超时，可重试",
        "rate_limited" => "Apple 暂时限制了刷新频率 · 10 分钟后重试",
        "apple_error" => "Apple 服务暂无法完成请求，可重试",
        "find_my_unavailable" => "Apple 未提供查找服务或设备列表",
        "terms" => "请先在 iCloud 网页接受 Apple 更新的条款",
        "locked" => "Apple 账户已锁定，请在 Apple 网站处理",
        "security_key" => "此原型支持验证码登录，此账户要求实体安全密钥",
        "storage_error" => "无法读写本机 iCloud 会话",
        "worker_error" => "iCloud 模块无法启动或已退出，请完整解压后重试",
        _ => "iCloud 请求失败，可重试"
    };

    private static T? Read<T>(string path) where T : class
    {
        try { return File.Exists(path) ? JsonSerializer.Deserialize<T>(File.ReadAllText(path)) : null; }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException) { return null; }
    }

    private static void Write<T>(string path, T value)
    {
        try
        {
            Directory.CreateDirectory(DataPath);
            File.WriteAllText(path + ".tmp", JsonSerializer.Serialize(value));
            File.Move(path + ".tmp", path, overwrite: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { }
    }

    private sealed record Position(double Left, double Top);
}
