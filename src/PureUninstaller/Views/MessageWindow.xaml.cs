using System.Windows;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class MessageWindow : Window
{
    private MessageWindow(Window? owner, string heading, string body)
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        Owner = owner;
        WindowStartupLocation = owner is null ? WindowStartupLocation.CenterScreen : WindowStartupLocation.CenterOwner;
        Heading.Text = heading;
        Body.Text = body;
    }

    public static void Show(Window? owner, string heading, string body)
    {
        var window = new MessageWindow(owner, heading, body) { CancelButton = { Visibility = Visibility.Collapsed }, OkButton = { IsDefault = true, IsCancel = true } };
        window.ShowDialog();
    }

    public static bool Confirm(Window? owner, string heading, string body, string action, bool danger = false, string cancel = "取消")
    {
        var window = new MessageWindow(owner, heading, body) { OkButton = { Content = action, IsDefault = !danger }, CancelButton = { Content = cancel } };
        if (danger) window.CancelButton.IsDefault = true;
        return window.ShowDialog() == true;
    }

    private void OnOk(object sender, RoutedEventArgs e)
    {
        if (CancelButton.Visibility == Visibility.Visible) DialogResult = true;
        else Close();
    }
}
