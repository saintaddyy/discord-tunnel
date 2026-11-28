using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Tunnel.App.ViewModels;

namespace Tunnel.App;

/// <summary>The one Tunnel window: Discord-dark chrome around <see cref="Views.ShellView"/>.</summary>
public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        SourceInitialized += (_, _) => UseDarkFrame();
    }

    /// <summary>An install in progress must not be cut off by closing the window (Discord would stay half-patched).</summary>
    protected override void OnClosing(CancelEventArgs e)
    {
        if (DataContext is InstallViewModel { Phase: InstallPhase.Running } or UninstallViewModel { IsRunning: true })
            e.Cancel = true;
        base.OnClosing(e);
    }

    /// <summary>Dark border and rounded corners from DWM on Windows 11 (ignored where unsupported).</summary>
    private void UseDarkFrame()
    {
        var hwnd = new WindowInteropHelper(this).Handle;
        var on = 1;
        _ = DwmSetWindowAttribute(hwnd, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref on, sizeof(int));
        var round = 2;   // DWMWCP_ROUND
        _ = DwmSetWindowAttribute(hwnd, 33 /* DWMWA_WINDOW_CORNER_PREFERENCE */, ref round, sizeof(int));
        var border = 0x00221F1E;   // COLORREF (0x00BBGGRR) of #1E1F22
        _ = DwmSetWindowAttribute(hwnd, 34 /* DWMWA_BORDER_COLOR */, ref border, sizeof(int));
    }

    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(nint hwnd, int attribute, ref int value, int size);
}
