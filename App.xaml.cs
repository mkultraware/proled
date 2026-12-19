using System.Threading;
using System.Windows;

namespace OledShield;

public partial class App : System.Windows.Application
{
    private Mutex? _singleInstanceMutex;
    private TrayApp? _tray;

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);

        var createdNew = false;
        _singleInstanceMutex = new Mutex(true, @"Global\OledShield.SingleInstance", out createdNew);
        if (!createdNew)
        {
            Shutdown();
            return;
        }

        _tray = new TrayApp();
        _tray.ExitRequested += () => Shutdown();
    }

    protected override void OnExit(ExitEventArgs e)
    {
        _tray?.Dispose();
        _tray = null;
        _singleInstanceMutex?.ReleaseMutex();
        _singleInstanceMutex?.Dispose();
        _singleInstanceMutex = null;
        base.OnExit(e);
    }
}
