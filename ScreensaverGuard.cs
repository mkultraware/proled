using Microsoft.Win32;

namespace OledShield;

/// <summary>
/// Turns the screensaver off while the shield is up and restores the
/// previous value when it comes down. No other power/input settings touched.
/// </summary>
internal sealed class ScreensaverGuard
{
    private const string KeyPath = @"Control Panel\Desktop";
    private const string ValueName = "ScreenSaveActive";

    private string? _previousValue;
    private bool _active;

    public void Enter()
    {
        if (_active) return;
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (key is null) return;
        _previousValue = key.GetValue(ValueName) as string;
        key.SetValue(ValueName, "0", RegistryValueKind.String);
        _active = true;
    }

    public void Exit()
    {
        if (!_active) return;
        using var key = Registry.CurrentUser.OpenSubKey(KeyPath, writable: true);
        if (key is not null && _previousValue is not null)
        {
            key.SetValue(ValueName, _previousValue, RegistryValueKind.String);
        }
        _previousValue = null;
        _active = false;
    }
}
