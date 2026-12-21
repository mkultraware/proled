using System.Drawing;
using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Threading;
using Microsoft.Win32;
using Forms = System.Windows.Forms;

namespace Proled;

internal sealed class TrayApp : IDisposable
{
    private const string SettingsKeyPath = @"Software\Proled";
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
    private DateTime? _lastPollUtc;
    private readonly Dispatcher _uiDispatcher;
    private Native.POINT _baselineCursor;
    private bool _baselineSet;
    private IntPtr _keyboardHook;
    private IntPtr _mouseHook;
    private readonly Native.LowLevelHookProc _keyboardHookProc;
    private readonly Native.LowLevelHookProc _mouseHookProc;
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
            Text = "Proled",
            ContextMenuStrip = _menu,
            Visible = true,
        };
        _icon.DoubleClick += (_, _) => ToggleShield();

        _pollTimer = new DispatcherTimer
        {
            Interval = TimeSpan.FromMilliseconds(200),
        };
        _pollTimer.Tick += (_, _) => PollInput();
        _keyboardHookProc = KeyboardHookProc;
        _mouseHookProc = MouseHookProc;
        _uiDispatcher = Dispatcher.CurrentDispatcher;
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
        _lastPollUtc = DateTime.UtcNow;
        _baselineSet = false;
        if (_suppressScreensaver) _screensaverGuard.Enter();
        InstallHooks();
        _pollTimer.Start();
        _displaySaverItem.Checked = true;
    }

    private void HideShield()
    {
        if (!_shieldActive) return;
        _pollTimer.Stop();
        UninstallHooks();
        _shield?.Hide();
        _screensaverGuard.Exit();
        _shieldActive = false;
        _displaySaverItem.Checked = false;
    }

    // No keep-alive, no input synthesis: Windows idle timeout still powers
    // the display off. Dismissal needs deliberate input only: a key press or
    // click (hooks), or a mouse move beyond 30px from where the cursor was
    // when the shield settled. A 1px drift / stray input tick must not end
    // the shield (that was the bug: GetLastInputInfo tick changed on any
    // single-pixel move).
    private void ReArm()
    {
        // Wake / stall: the first input after the display or the message
        // pump was asleep must not dismiss the shield — it only wakes it.
        // Reset the grace period and cursor baseline, then let the next
        // deliberate input dismiss.
        _shownAtUtc = DateTime.UtcNow;
        _baselineSet = false;
    }

    private void PollInput()
    {
        var now = DateTime.UtcNow;
        bool stalled = _lastPollUtc.HasValue && now - _lastPollUtc.Value > TimeSpan.FromSeconds(2.5);
        _lastPollUtc = now;
        if (stalled) ReArm();
        if (now - _shownAtUtc < TimeSpan.FromSeconds(1.5)) return;
        if (!Native.GetCursorPos(out var cursor)) return;
        if (!_baselineSet)
        {
            _baselineCursor = cursor;
            _baselineSet = true;
            return;
        }
        long dx = cursor.X - _baselineCursor.X;
        long dy = cursor.Y - _baselineCursor.Y;
        if (dx * dx + dy * dy > 30L * 30L)
        {
            HideShield();
            return;
        }
        _shield?.Reassert();
    }

    private void InstallHooks()
    {
        var module = Native.GetModuleHandle(null);
        _keyboardHook = Native.SetWindowsHookEx(Native.WH_KEYBOARD_LL, _keyboardHookProc, module, 0);
        _mouseHook = Native.SetWindowsHookEx(Native.WH_MOUSE_LL, _mouseHookProc, module, 0);
    }

    private void UninstallHooks()
    {
        if (_keyboardHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_keyboardHook); _keyboardHook = IntPtr.Zero; }
        if (_mouseHook != IntPtr.Zero) { Native.UnhookWindowsHookEx(_mouseHook); _mouseHook = IntPtr.Zero; }
    }

    private IntPtr KeyboardHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && (wParam == Native.WM_KEYDOWN || wParam == Native.WM_SYSKEYDOWN)
            && lParam != IntPtr.Zero)
        {
            var hook = Marshal.PtrToStructure<Native.KBDLLHOOKSTRUCT>(lParam);
            if (!IsTrivialKey((int)hook.VkCode)) DismissFromHook();
        }
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private static bool IsTrivialKey(int vkCode) => vkCode is
        Native.VK_SHIFT or Native.VK_CONTROL or Native.VK_MENU
        or Native.VK_CAPITAL or Native.VK_NUMLOCK or Native.VK_SCROLL
        or Native.VK_LSHIFT or Native.VK_RSHIFT
        or Native.VK_LCONTROL or Native.VK_RCONTROL
        or Native.VK_LMENU or Native.VK_RMENU
        or Native.VK_LWIN or Native.VK_RWIN;

    private IntPtr MouseHookProc(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && wParam is Native.WM_LBUTTONDOWN or Native.WM_RBUTTONDOWN
            or Native.WM_MBUTTONDOWN or Native.WM_XBUTTONDOWN)
            DismissFromHook();
        return Native.CallNextHookEx(IntPtr.Zero, nCode, wParam, lParam);
    }

    private void DismissFromHook()
    {
        if (!_shieldActive) return;
        var now = DateTime.UtcNow;
        // Input arriving after a poll stall is the wake gesture itself,
        // not a dismissal: re-arm and wait for the next deliberate input.
        if (_lastPollUtc.HasValue && now - _lastPollUtc.Value > TimeSpan.FromSeconds(2.5))
        {
            ReArm();
            _lastPollUtc = now;
            return;
        }
        if (now - _shownAtUtc < TimeSpan.FromSeconds(1.5)) return;
        _uiDispatcher.BeginInvoke(() => { if (_shieldActive) HideShield(); });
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
        if (_shieldActive && _suppressScreensaver) _screensaverGuard.Enter();
        if (!_suppressScreensaver) _screensaverGuard.Exit();
    }

    private void ToggleStartWithWindows()
    {
        bool enable = !IsStartWithWindows();
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: true);
        if (key is null) return;
        if (enable)
        {
            key.SetValue("Proled", $"\"{System.Diagnostics.Process.GetCurrentProcess().MainModule?.FileName}\"", RegistryValueKind.String);
        }
        else
        {
            key.DeleteValue("Proled", throwOnMissingValue: false);
        }
        _startWithWindowsItem.Checked = enable;
    }

    private static bool IsStartWithWindows()
    {
        using var key = Registry.CurrentUser.OpenSubKey(RunKeyPath, writable: false);
        return key?.GetValue("Proled") is not null;
    }

    private static void ShowAbout() =>
        System.Windows.MessageBox.Show(
            "Proled\n\n" +
            "DisplaySaver covers the selected monitor with static black. " +
            "No mouse jiggle and no keep-alive, so Windows still powers the " +
            "display off after its idle timeout.\n\n" +
            "Move the mouse or press a key to dismiss.\n\n" +
            "Screensaver suppression (if enabled) is restored when the shield closes.",
            "Proled",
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
            using var stream = typeof(TrayApp).Assembly.GetManifestResourceStream("Proled.app.ico");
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
