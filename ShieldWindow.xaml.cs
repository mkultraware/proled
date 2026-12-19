using System.Drawing;
using System.Windows;
using System.Windows.Interop;
using Forms = System.Windows.Forms;

namespace OledShield;

public partial class ShieldWindow : Window
{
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
        Rectangle bounds = screen.Bounds;
        Topmost = true;
        Show();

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
