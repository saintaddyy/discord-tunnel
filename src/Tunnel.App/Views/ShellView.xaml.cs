using System.Windows;
using System.Windows.Controls;

namespace Tunnel.App.Views;

/// <summary>Window content: Discord-style title bar plus the page for the current view model.</summary>
public partial class ShellView : UserControl
{
    public ShellView()
    {
        InitializeComponent();
    }

    private void OnMinimize(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is { } w)
            w.WindowState = WindowState.Minimized;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Window.GetWindow(this)?.Close();
}
