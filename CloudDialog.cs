using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace BatteryCard;

internal sealed partial class CloudDialog : Window
{
    private readonly Func<string, string?, string?, string?, bool, Task<CloudReply>> run;
    private readonly Func<Task<CloudReply>> readStorage;
    private bool busy;

    public CloudDialog(Func<string, string?, string?, string?, bool, Task<CloudReply>> run,
        Func<Task<CloudReply>> readStorage, string state, bool saved)
    {
        this.run = run;
        this.readStorage = readStorage;
        InitializeComponent();
        SetView(state, saved);
        Loaded += (_, _) =>
        {
            Motion.Appear(Surface, 5);
            if (VerifyForm.IsVisible) CodeInput.Focus();
            else if (LoginForm.IsVisible) EmailInput.Focus();
        };
        Closing += (_, args) => args.Cancel = busy;
        PreviewKeyDown += (_, args) =>
        {
            if (args.Key != Key.Escape || busy) return;
            args.Handled = true;
            Close();
        };
    }

    private void SetView(string state, bool saved)
    {
        var challenge = state is "mfa" or "bad_code" or "new_code" or "code_unavailable";
        var connected = state is "ok" or "authenticated" || (saved && state is not ("needs_login" or "login_failed" or "terms" or "security_key"));
        var previous = VerifyForm.Visibility;
        VerifyForm.Visibility = challenge ? Visibility.Visible : Visibility.Collapsed;
        LoginForm.Visibility = !challenge && !connected ? Visibility.Visible : Visibility.Collapsed;
        AccountAction.Visibility = (connected || saved) && !challenge ? Visibility.Visible : Visibility.Collapsed;
        StoragePanel.Visibility = connected && !challenge ? Visibility.Visible : Visibility.Collapsed;
        Form.Visibility = challenge || !connected ? Visibility.Visible : Visibility.Collapsed;
        ViewTitle.Text = challenge ? "验证 Apple 账户" : connected ? "iCloud 设置" : "连接 iCloud";
        StatusMessage.Text = state == "signed_out" ? "使用 Apple 账户连接查找服务。密码不会保存到磁盘。"
            : MainWindow.CloudStatusText(state);
        if (IsLoaded && VerifyForm.Visibility != previous)
            Motion.Appear(Form, 4);
    }

    private void CloseClick(object sender, RoutedEventArgs args) => Close();

    private async void StorageClick(object sender, RoutedEventArgs args)
    {
        if (busy) return;
        busy = true;
        StorageButton.IsEnabled = CloseButton.IsEnabled = AccountAction.IsEnabled = false;
        StorageSummary.Text = "正在读取存储用量…";
        StorageSummary.Visibility = Visibility.Visible;
        StorageMeter.Visibility = StorageBreakdown.Visibility = Visibility.Collapsed;
        var reply = await readStorage();
        busy = false;
        StorageButton.IsEnabled = CloseButton.IsEnabled = AccountAction.IsEnabled = true;
        if (reply.Storage is not { TotalBytes: > 0 } storage)
        {
            StorageSummary.Text = reply.Status == "storage_unavailable" ? "Apple 暂未提供存储用量。"
                : MainWindow.CloudStatusText(reply.Status);
            if (reply.Status is "signed_out" or "needs_login")
            {
                SetView("needs_login", true);
                EmailInput.Focus();
            }
            return;
        }
        StorageSummary.Text = $"已用 {Size(storage.UsedBytes)} / {Size(storage.TotalBytes)}";
        StorageMeter.Visibility = Visibility.Visible;
        StorageMeter.Level = (double)storage.UsedBytes / storage.TotalBytes;
        StorageButton.Content = "刷新 iCloud 存储用量";
        var labels = new (string Key, string Name)[]
            { ("photos", "照片"), ("backup", "备份"), ("docs", "文件"), ("mail", "邮件"), ("messages", "信息") };
        var breakdown = labels.Where(item => storage.Categories.ContainsKey(item.Key))
            .Select(item => $"{item.Name} {Size(storage.Categories[item.Key])}").ToArray();
        StorageBreakdown.Text = string.Join("  ·  ", breakdown);
        StorageBreakdown.Visibility = breakdown.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private static string Size(long bytes) => bytes >= 1_000_000_000
        ? $"{bytes / 1_000_000_000d:0.#} GB"
        : $"{bytes / 1_000_000d:0.#} MB";

    private async void SubmitClick(object sender, RoutedEventArgs args)
    {
        if (sender is Button { Tag: string command }) await Submit(command);
    }

    private async Task Submit(string command)
    {
        if (busy) return;
        if (command == "back")
        {
            SetView("signed_out", false);
            EmailInput.Focus();
            return;
        }
        var secret = command == "login" ? PasswordInput.Password : null;
        if (command == "login" && (string.IsNullOrWhiteSpace(EmailInput.Text) || string.IsNullOrEmpty(secret)))
        {
            StatusMessage.Text = "请输入 Apple 账户邮箱和密码";
            return;
        }
        if (command == "verify" && (CodeInput.Text.Length != 6 || !CodeInput.Text.All(char.IsAsciiDigit)))
        {
            StatusMessage.Text = "请输入六位数字验证码";
            return;
        }

        busy = true;
        Form.IsEnabled = AccountAction.IsEnabled = CloseButton.IsEnabled = false;
        StatusMessage.Text = command == "verify" ? "正在向 Apple 验证并建立受信任会话…" : "正在连接 Apple…";
        PasswordInput.Clear();
        var reply = await run(command, EmailInput.Text.Trim(), secret, CodeInput.Text.Trim(), MainlandOption.IsChecked == true);
        busy = false;
        Form.IsEnabled = AccountAction.IsEnabled = CloseButton.IsEnabled = true;
        if (reply.Status is "ok" or "authenticated" || (command == "logout" && reply.Status == "signed_out"))
        {
            Close();
            return;
        }
        var view = reply.Status;
        if (VerifyForm.IsVisible && view is "network" or "apple_error" or "error") view = "mfa";
        SetView(view, AccountAction.IsVisible);
        StatusMessage.Text = reply is { Status: "mfa", Method: "sms" } ? "Apple 已请求通过短信发送验证码"
            : MainWindow.CloudStatusText(reply.Status);
        if (VerifyForm.IsVisible)
        {
            CodeInput.Clear();
            CodeInput.Focus();
        }
    }
}
