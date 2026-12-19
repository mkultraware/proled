using System.Drawing;
using System.IO;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace OledShield;

internal sealed class TrayApp : IDisposable
{
    private const string SettingsKeyPath = @"Software\OledShield";
    private const string RunKeyPath = @"Software\Microsoft\Windows\CurrentVersion\Run";

    private readonly Forms.NotifyIcon _icon;
    private readonly Forms.ContextMenuStrip _menu;
    private readonly Forms.ToolStripMenuItem _displaySaverItem;
    private readonly Forms.ToolStripMenuItem _suppressItem;
    private readonly Forms.ToolStripMenuItem _startWithWindowsItem;
    private readonly ScreensaverGuard _screensaverGuard = new();
    private readonly DispatcherTimer _pollTimer;

    private ShieldWindow? _shield;
    private Forms.Screen _targetScreen;
    private bool _shieldActive;
    private bool _suppressScreensaver;
    private DateTime _shownAtUtc;
    private uint _baselineTick;
    private bool _baselineSet;
    private bool _disposed;

    public event Action? ExitRequested;

    public TrayApp()
    {
        _targetScreen = LoadTargetScreen();
        _suppressScreensaver = LoadSuppressScreensaver();

        _displaySaverItem = new Forms.ToolStripMenuItem("DisplaySaver")
        {
            CheckOnClick = false,
            Checked = false,
        };
        _displaySaverItem.Click += (_, _) => ToggleShield();

        var monitorItem = new Forms.ToolStripMenuItem("Shield monitor");
        monitorItem.DropDownOpening += (_, _) => RefreshMonitorMenu(monitorItem);

        _suppressItem = new Forms.ToolStripMenuItem("Suppress screensaver while shielded")
        {
            CheckOnClick = false,
        };
        _suppressItem.Click += (_, _) => ToggleSuppressScreensaver();

        _startWithWindowsItem = new Forms.ToolStripMenuItem("Start with Windows")
        {
            CheckOnClick = false,
        };
        _startWithWindowsItem.Click += (_, _) => ToggleStartWithWindows();

        var aboutItem = new Forms.ToolStripMenuItem("About...");
        aboutItem.Click += (_, _) => ShowAbout();

        var exitItem = new Forms.ToolStripMenuItem("Exit");
        exitItem.Click += (_, _) => Exit();

        _menu = new Forms.ContextMenuStrip
        {
            Items =
            {
                _displaySaverItem,
                new Forms.ToolStripSeparator(),
                monitorItem,
                _suppressItem,
                _startWithWindowsItem,
                new Forms.ToolStripSeparator(),
                aboutItem,
                exitItem,
            },
        };
        _menu.Opening += (_, _) => RefreshChecks();

        _icon = new Forms.NotifyIcon
        {
            Icon = LoadIcon(),
            Text = "OledShield",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ToggleShield();

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _pollTimer.Tick += (_, _) => PollInput();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        HideShield();
        _pollTimer.Stop();
        _icon.Visible = false;
        _icon.Dispose();
        _menu.Dispose();
        _shield?.Close();
        _shield = null;
    }

    // ---------- shield ----------

    private void ToggleShield()
    {
        if (_shieldActive) HideShield(); else ShowShield();
    }

    private void ShowShield()
    {
        _targetScreen = FindScreen(LoadSavedDeviceName()) ?? _targetScreen;

        _shield ??= new ShieldWindow();
        _shield.PlaceOn(_targetScreen);

        _shieldActive = true;
        _shownAtUtc = DateTime.UtcNow;
        _baselineSet = false;
        if (_suppressScreensaver) _screensaverGuard.Enter();
        _pollTimer.Start();
        _displaySaverItem.Checked = true;
    }

    private void HideShield()
    {
        if (!_shieldActive) return;
        _pollTimer.Stop();
        _shield?.Hide();
        _screensaverGuard.Exit();
        _shieldActive = false;
        _displaySaverItem.Checked = false;
    }

    // No keep-alive, no input synthesis: Windows idle timeout still powers
    // the display off. Any real input after a grace period dismisses us.
    private void PollInput()
    {
        if (DateTime.UtcNow - _shownAtUtc < TimeSpan.FromSeconds(1.5)) return;
        uint tick = Native.GetLastInputTick();
        if (!_baselineSet)
        {
            _baselineTick = tick;
            _baselineSet = true;
            return;
        }
        if (tick != _baselineTick) HideShield();
    }

    private void SelectMonitor(Forms.Screen screen)
    {
        _targetScreen = screen;
        SaveTargetDevice(screen.DeviceName);
        if (_shieldActive)
        {
            _shield?.PlaceOn(screen);
            _shownAtUtc = DateTime.UtcNow;
            _baselineSet = false;
        }
    }

    // ---------- menu ----------

    private void RefreshMonitorMenu(Forms.ToolStripMenuItem parent)
    {
        parent.DropDownItems.Clear();
        foreach (Forms.Screen screen in Forms.Screen.AllScreens)
        {
            var item = new Forms.ToolStripMenuItem(
                $"{(screen.Primary ? "Primary" : "Secondary")} · {screen.Bounds.Width}×{screen.Bounds.Height} · {screen.DeviceName}",
                null,
                (_, _) => SelectMonitor(screen))
            {
                CheckOnClick = false,
                Checked = string.Equals(screen.DeviceName, _targetScreen.DeviceName, StringComparison.OrdinalIgnoreCase),
            };
            parent.DropDownItems.Add(item);
        }
    }

    private void RefreshChecks()
    {
        _displaySaverItem.Checked = _shieldActive;
        _suppressItem.Checked = _suppressScreensaver;
        _startWithWindowsItem.Checked = IsStartWithWindows();
    }

    private void ToggleSuppressScreensaver()
    {
        _suppressScreensaver = !_suppressScreensaver;
        SaveSuppressScreensaver(_suppressScreensaver);
        _suppressItem.Checked = _suppressScreensaver;
        if (!_suppressScreensaver) _screensaverGuard.Exit();
    }

    private void ToggleStartWithWindows()
    {
        bool enable = !IsStartWithWindows();
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key is null) return;
        if (enable)
        {
            key.SetValue("OledShield", $"\"{System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("OledShield", throwOnMissingValue: false);
        }
        _startWithWindowsItem.Checked = enable;
    }

    private static bool IsStartWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue("OledShield") is not null;
    }

    private static void ShowAbout() =>
        System.Windows.MessageBox.Show(
            "OledShield\n\n" +
            "DisplaySaver covers the selected monitor with static black. " +
            "No mouse jiggle and no keep-alive, so Windows still powers the " +
            "display off after its idle timeout.\n\n" +
            "Move the mouse or press a key to dismiss.\n\n" +
            "Screensaver suppression (if enabled) is restored when the shield closes.",
            "OledShield",
            MessageBoxButton.OK,
            MessageBoxImage.Information);

    private void Exit() => ExitRequested?.Invoke();

    // ---------- persistence ----------

    private static string? LoadSavedDeviceName()
    {
        using var key = Registry.CurrentUser.OpenSubKey(SettingsKeyPath, writable: false);
        return key?.GetValue("TargetDevice") as string;
    }

    private static void SaveTargetDevice(string deviceName)
    {
        using var key = Registry.CurrentUser.CreateSubKey(SettingsKeyPath);
        key.SetValue("TargetDevice", deviceName, RegistryValueKind.String);
    }

    private static bool LoadSuppressScreensaver()
    {
        using var key = Registry.CurrentUser.OpenSubKey(SettingsKeyPath, writable: false);
        return key?.GetValue("SuppressScreensaver") is not null
            ? Convert.ToInt32(key.GetValue("SuppressScreensaver")) != 0
            : true;
    }

    private static void SaveSuppressScreensaver(bool value)
    {
        using var key = Registry.CurrentUser.CreateSubKey(SettingsKeyPath);
        key.SetValue("SuppressScreensaver", value ? 1 : 0, RegistryValueKind.DWord);
    }

    private Forms.Screen LoadTargetScreen()
    {
        var saved = LoadSavedDeviceName();
        return FindScreen(saved) ?? Forms.Screen.PrimaryScreen ?? Forms.Screen.AllScreens[0];
    }

    private static Forms.Screen? FindScreen(string? deviceName)
    {
        if (string.IsNullOrWhiteSpace(deviceName)) return null;
        foreach (Forms.Screen screen in Forms.Screen.AllScreens)
        {
            if (string.Equals(screen.DeviceName, deviceName, StringComparison.OrdinalIgnoreCase))
                return screen;
        }
        return null;
    }

    private static Icon LoadIcon()
    {
        try
        {
            using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("OledShield.app.ico");
            if (stream is not null) return new Icon(stream);
        }
        catch { /* fall through to file / fallback */ }
        try
        {
            var path = Path.Combine(AppContext.BaseDirectory, "app.ico");
            if (File.Exists(path)) return new Icon(path);
        }
        catch { /* fall back below */ }
        return SystemIcons.Application;
    }
}
