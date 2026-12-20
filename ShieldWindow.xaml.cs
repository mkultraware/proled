using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace Proled;

public partial class ShieldWindow : Window
{
    private Rectangle? _bounds;

    public ShieldWindow()
    {
        InitializeComponent();
    }

    /// <summary>
    /// Covers the given monitor with static black, in physical pixels
    /// (SetWindowPos bypasses WPF DPI scaling).
    /// </summary>
    public void PlaceOn(Forms.Screen screen)
    {
        _bounds = screen.Bounds;
        Topmost = true;
        Show();
        Position();
    }

    /// <summary>
    /// Restores topmost + bounds. Called periodically while shielded, so a
    /// window that appears over the shield (or a display sleep/wake) does
    /// not leave the monitor uncovered.
    /// </summary>
    public void Reassert()
    {
        if (_bounds is not null && IsVisible) Position();
    }

    private void Position()
    {
        if (_bounds is not { } bounds) return;
        var handle = new WindowInteropHelper(this).Handle;
        if (handle != IntPtr.Zero)
        {
            Native.SetWindowPos(
                handle, Native.HWND_TOPMOST,
                bounds.X, bounds.Y, bounds.Width, bounds.Height,
                Native.SWP_SHOWWINDOW | Native.SWP_NOACTIVATE);
        }
    }
}
