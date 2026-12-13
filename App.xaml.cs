using System.Windows;

namespace BatteryCard;

public partial class App : Application
{
    private Mutex? instance;
    private Appearance? appearance;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        var demo = e.Args.Contains("--demo", StringComparer.OrdinalIgnoreCase);
        instance = new Mutex(true, demo ? "Local\\BatteryCard.Demo" : "Local\\BatteryCard", out var first);
        if (!first)
        {
            Shutdown();
            return;
        }
        appearance = new Appearance(this);
        MainWindow = new MainWindow(demo);
        MainWindow.Show();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        appearance?.Dispose();
        instance?.Dispose();
        base.OnExit(e);
    }
}
