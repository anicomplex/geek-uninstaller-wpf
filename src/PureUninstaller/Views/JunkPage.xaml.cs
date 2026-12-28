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

    private void OnStop(object sender, RoutedEventArgs e) => ViewModel.Stop();
    private void OnSelectRecommended(object sender, RoutedEventArgs e) => ViewModel.SelectRecommended();
    private void OnSelectNone(object sender, RoutedEventArgs e) => ViewModel.SelectNone();

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var groups = ViewModel.Checked;
        if (groups.Count == 0) return;
        // 建议清理的只报个数，自己勾的“可选”项要逐个列出后果
        var suggested = groups.Where(g => g.Recommended).ToList();
        var parts = new List<string>();
        if (suggested.Count > 0) parts.Add($"建议清理的 {suggested.Count} 项（{JunkViewModel.Format(suggested.Sum(g => g.Size))}）");
        parts.AddRange(groups.Where(g => !g.Recommended).Select(g => $"{g.Title}：{g.Detail}"));
        if (!MessageWindow.Confirm(Window.GetWindow(this), $"清理 {JunkViewModel.Format(groups.Sum(g => g.Size))} 垃圾？", string.Join("\n", parts) + "\n\n直接删除，不进回收站，无法还原。", "清理", danger: true)) return;
        await ViewModel.CleanAsync(groups);
    }

    private void OnStorage(object sender, RoutedEventArgs e) => Process.Start(new ProcessStartInfo("ms-settings:storagesense") { UseShellExecute = true });
}
