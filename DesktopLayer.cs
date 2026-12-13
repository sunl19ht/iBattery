using System.Runtime.InteropServices;
using System.Windows.Interop;
using System.Windows.Threading;

namespace BatteryCard;

internal sealed class DesktopLayer : IDisposable
{
    private const int ExtendedStyle = -20;
    private const int ToolWindow = 0x80;
    private const int Topmost = 8;
    private const int NoActivate = 0x08000000;
    private const int PopupDisabled = unchecked((int)0x88000000);
    private const int WindowPosChanging = 0x46;
    private const int SystemCommand = 0x112;
    private const int MinimizeCommand = 0xF020;
    private const uint NoZOrder = 0x0004;
    private const uint PlacementFlags = 0x0613;
    private static readonly nint Bottom = 1;
    private readonly nint card;
    private readonly HwndSource cardSource;
    private readonly HwndSource sentinel;
    private readonly DispatcherTimer timer;
    private bool showingDesktop;

    public DesktopLayer(nint card)
    {
        this.card = card;
        cardSource = HwndSource.FromHwnd(card);
        sentinel = new HwndSource(new HwndSourceParameters("BatteryCard desktop sentinel")
        {
            WindowStyle = PopupDisabled,
            ExtendedWindowStyle = ToolWindow | NoActivate,
            Width = 1,
            Height = 1,
            HwndSourceHook = SentinelHook
        });
        Place(sentinel.Handle, Bottom);
        Place(card, Bottom);
        cardSource.AddHook(CardHook);
        timer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromMilliseconds(180) };
        timer.Tick += (_, _) => Check();
        timer.Start();
        Check();
    }

    public bool Paused { get; set; }
    public bool UserMinimized { get; set; }

    public void Check()
    {
        if (Paused) return;
        var host = FindIconHost();
        if (host == 0) return;

        var order = new List<(nint Handle, bool Topmost)>();
        var window = GetTopWindow(0);
        while (window != 0 && order.Count < 4096)
        {
            order.Add((window, (GetWindowLong(window, ExtendedStyle) & Topmost) != 0));
            window = GetWindow(window, 2);
        }
        var hostIndex = order.FindIndex(item => item.Handle == host);
        var sentinelIndex = order.FindIndex(item => item.Handle == sentinel.Handle);
        var cardIndex = order.FindIndex(item => item.Handle == card);
        if (hostIndex < 0 || sentinelIndex < 0 || cardIndex < 0) return;

        showingDesktop = hostIndex < sentinelIndex;
        if (IsIconic(card))
        {
            if (!showingDesktop) UserMinimized = true;
            if (UserMinimized) return;
            ShowWindow(card, 4); // SW_SHOWNOACTIVATE
        }
        else UserMinimized = false;
        if (GetForegroundWindow() == card) return;

        if (!showingDesktop)
        {
            if (cardIndex < hostIndex) Place(card, Bottom);
            return;
        }

        if (cardIndex < hostIndex) return;
        for (var index = hostIndex - 1; index >= 0; index--)
            if (order[index].Topmost && Place(card, order[index].Handle)) return;
        Place(card, 0); // HWND_TOP, in the normal window band.
    }

    private static nint FindIconHost()
    {
        var shell = GetShellWindow();
        if (shell == 0) return 0;
        if (FindWindowEx(shell, 0, "SHELLDLL_DefView", null) != 0) return shell;
        GetWindowThreadProcessId(shell, out var shellProcess);
        for (nint worker = 0; (worker = FindWindowEx(0, worker, "WorkerW", null)) != 0;)
        {
            GetWindowThreadProcessId(worker, out var process);
            if (process == shellProcess && IsWindowVisible(worker) && FindWindowEx(worker, 0, "SHELLDLL_DefView", null) != 0)
                return worker;
        }
        return 0;
    }

    private static bool Place(nint handle, nint after) => SetWindowPos(handle, after, 0, 0, 0, 0, PlacementFlags);

    private static nint SentinelHook(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == WindowPosChanging && lparam != 0)
        {
            var position = Marshal.PtrToStructure<WindowPosition>(lparam);
            position.Flags |= NoZOrder;
            Marshal.StructureToPtr(position, lparam, false);
        }
        return 0;
    }

    private nint CardHook(nint hwnd, int message, nint wparam, nint lparam, ref bool handled)
    {
        if (message == SystemCommand && ((long)wparam & 0xfff0) == MinimizeCommand)
            UserMinimized = true;
        return 0;
    }

    public void Dispose()
    {
        timer.Stop();
        if (!cardSource.IsDisposed) cardSource.RemoveHook(CardHook);
        sentinel.Dispose();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WindowPosition
    {
        public nint Handle, InsertAfter;
        public int X, Y, Width, Height;
        public uint Flags;
    }

    [DllImport("user32.dll")] private static extern nint GetShellWindow();
    [DllImport("user32.dll")] private static extern nint GetForegroundWindow();
    [DllImport("user32.dll")] private static extern nint GetTopWindow(nint hwnd);
    [DllImport("user32.dll")] private static extern nint GetWindow(nint hwnd, uint command);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(nint hwnd);
    [DllImport("user32.dll")] private static extern bool IsIconic(nint hwnd);
    [DllImport("user32.dll")] private static extern bool ShowWindow(nint hwnd, int command);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(nint hwnd, out uint process);
    [DllImport("user32.dll", EntryPoint = "FindWindowExW", CharSet = CharSet.Unicode)]
    private static extern nint FindWindowEx(nint parent, nint after, string className, string? title);
    [DllImport("user32.dll", EntryPoint = "GetWindowLongW")] private static extern int GetWindowLong(nint hwnd, int index);
    [DllImport("user32.dll")] private static extern bool SetWindowPos(nint hwnd, nint after, int x, int y, int width, int height, uint flags);
}
