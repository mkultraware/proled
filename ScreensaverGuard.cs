using Microsoft.Win32;

namespace Proled;

/// <summary>
/// Turns the screensaver off while the shield is up and restores the
/// previous value when it comes down. No other power/input settings touched.
///
/// A direct registry write alone is not enough: user32 may keep the cached
/// desktop setting, so the screensaver still fires at its timeout (60s on
/// this machine, before the 180s display-off). Set it through
/// SystemParametersInfo too, which updates the profile and broadcasts
/// WM_SETTINGCHANGE so the change takes effect immediately.
/// </summary>
internal sealed class ScreensaverGuard
{
    private const string KeyPath = @"Control Panel\Desktop";
    private const string ValueName = "ScreenSaveActive";
    private const uint SetFlags = Native.SPIF_UPDATEINIFILE | Native.SPIF_SENDWININICHANGE;

    private object? _previousValue;
    private RegistryValueKind _previousKind;
    private bool _hadPreviousValue;
    private bool _active;

    public void Enter()
    {
        if (_active) return;
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true))
        {
            if (key is not null)
            {
                _hadPreviousValue = key.GetValueNames().Contains(ValueName);
                if (_hadPreviousValue)
                {
                    _previousValue = key.GetValue(ValueName);
                    _previousKind = key.GetValueKind(ValueName);
                }
                key.SetValue(ValueName, "0", RegistryValueKind.String);
            }
        }
        SetScreensaverActive(false);
        _active = true;
    }

    public void Exit()
    {
        if (!_active) return;
        _active = false;
        // Missing value defaults to enabled in Windows; an explicit "0" restores to disabled.
        bool restoreActive = !_hadPreviousValue || _previousValue as string != "0";
        using (var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true))
        {
            if (key is not null)
            {
                if (_hadPreviousValue && _previousValue is not null)
                    key.SetValue(ValueName, _previousValue, _previousKind);
                else
                    key.DeleteValue(ValueName, throwOnMissingValue: false);
            }
        }
        SetScreensaverActive(restoreActive);
        _previousValue = null;
        _hadPreviousValue = false;
    }

    private static void SetScreensaverActive(bool active)
    {
        Native.SystemParametersInfo(
            Native.SPI_SETSCREENSAVEACTIVE, active ? 1u : 0u, IntPtr.Zero, SetFlags);
        // Verify through the same API Windows reads; retry once if it did not stick.
        var current = false;
        if (Native.SystemParametersInfo(Native.SPI_GETSCREENSAVEACTIVE, 0, ref current, 0) && current != active)
        {
            Native.SystemParametersInfo(
                Native.SPI_SETSCREENSAVEACTIVE, active ? 1u : 0u, IntPtr.Zero, SetFlags);
        }
    }
}
