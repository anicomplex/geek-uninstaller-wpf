using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class JunkPage : UserControl
{
    public JunkPage()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public JunkViewModel ViewModel { get; } = new();

    public async void EnsureScanned()
    {
        if (!ViewModel.HasScanned) await ViewModel.ScanAsync();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await ViewModel.ScanAsync();

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var groups = ViewModel.Checked;
        if (groups.Count == 0) return;
        var list = string.Join("\n", groups.Select(g => $"{g.Title}（{JunkViewModel.Format(g.Size)}）"));
        if (!MessageWindow.Confirm(Window.GetWindow(this), $"清理 {JunkViewModel.Format(groups.Sum(g => g.Size))} 垃圾？", $"{list}\n\n文件会直接删除，不进回收站，无法还原。", "清理", danger: true)) return;
        await ViewModel.CleanAsync(groups);
    }

    private void OnStorage(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true });
}
