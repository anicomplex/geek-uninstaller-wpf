using System.Windows;
using System.Windows.Controls;
using PureUninstaller.Core.Models;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class LeftoverWindow : Window
{
    private readonly LeftoverViewModel _vm;

    public LeftoverWindow(IEnumerable<LeftoverItem> items)
    {
        InitializeComponent();
        ThemeManager.ApplyTitleBar(this);
        DataContext = _vm = new LeftoverViewModel(items);
        Note.Text = (App.Settings.UseRecycleBin ? "文件移入回收站，" : "文件会永久删除，") + "注册表删除前自动备份。标有“请核对”的项目只是名称相近，默认不勾选。";
    }

    private void OnAll(object sender, RoutedEventArgs e) => _vm.ToggleAll(((CheckBox)sender).IsChecked == true);

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (_vm.CheckedCount == 0) return;
        DeleteButton.IsEnabled = CloseButton.IsEnabled = false;
        var (_, failed, _) = await _vm.RemoveCheckedAsync();
        DeleteButton.IsEnabled = CloseButton.IsEnabled = true;
        // 全部成功就关闭；有失败项时留在窗口里显示原因。
        if (failed == 0) Close();
    }
}
