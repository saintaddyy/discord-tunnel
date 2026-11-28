using System.Windows;
using Tunnel.App.ViewModels;

namespace Tunnel.App.Views;

/// <summary>Discord-style yes/no dialog (a system MessageBox would look foreign next to the dark window).</summary>
public partial class ConfirmDialog : Window
{
    public ConfirmDialog(Strings s, string message)
    {
        InitializeComponent();
        TitleText.Text = s["ConfirmTitle"];
        MessageText.Text = message;
        YesButton.Content = s["Continue"];
        NoButton.Content = s["Cancel"];
    }

    public static bool Ask(Window? owner, Strings s, string message)
    {
        var d = new ConfirmDialog(s, message);
        if (owner is { IsVisible: true })
            d.Owner = owner;
        else
            d.WindowStartupLocation = WindowStartupLocation.CenterScreen;
        return d.ShowDialog() == true;
    }

    private void OnYes(object sender, RoutedEventArgs e) => DialogResult = true;

    private void OnNo(object sender, RoutedEventArgs e) => DialogResult = false;
}
