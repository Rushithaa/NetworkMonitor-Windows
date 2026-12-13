using System.Threading;
using System.Windows;

namespace NetworkMonitor.Desktop;

public partial class App : Application
{
    private Mutex? instance;

    protected override void OnStartup(StartupEventArgs e)
    {
        instance = new Mutex(true, @"Local\NetworkMonitor-Windows", out var first);
        if (!first)
        {
            MessageBox.Show("NetworkMonitor is already running. Open it from the notification area.", "NetworkMonitor");
            Shutdown();
            return;
        }
        base.OnStartup(e);
    }

    protected override void OnExit(ExitEventArgs e)
    {
        instance?.Dispose();
        base.OnExit(e);
    }
}
