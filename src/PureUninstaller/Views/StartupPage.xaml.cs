using System.IO;
using System.Windows;
using System.Windows.Controls;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class StartupPage : UserControl
{
    public StartupPage()
    {
        InitializeComponent();
        DataContext = ViewModel;
        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await ViewModel.LoadAsync(); };
    }

    public StartupViewModel ViewModel { get; } = new();

    private Window Owner => Window.GetWindow(this)!;
    private static StartupItemViewModel? ItemOf(object sender) => (sender as FrameworkElement)?.DataContext as StartupItemViewModel;

    private async void OnRefresh(object sender, RoutedEventArgs e) => await ViewModel.LoadAsync();

    private async void OnSwitch(object sender, RoutedEventArgs e)
    {
        // 读屏软件切换开关时不会触发 Click，所以监听状态变化；与实际状态一致的是绑定刷新，不用处理。
        var enabled = ((CheckBox)sender).IsChecked == true;
        if (ItemOf(sender) is not { } item || item.IsBusy || item.IsEnabled == enabled) return;
        var confirmed = enabled || item.Item.Kind != StartupKind.Service || MessageWindow.Confirm(Owner, $"停用服务“{item.Name}”？",
            "有些服务是显卡、声卡、打印机驱动或安全软件需要的，停用后相关功能可能不可用。\n\n停用后可以在这里重新打开。", "停用", danger: true);
        if (confirmed) await ViewModel.SwitchAsync(item, enabled);
        // 开关已经自己翻转，以实际结果为准。
        ((CheckBox)sender).GetBindingExpression(CheckBox.IsCheckedProperty)?.UpdateTarget();
    }

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender)?.Item.App is not { } app) return;
        await UninstallFlow.UninstallAsync(Owner, app);
        await ViewModel.LoadAsync();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is { } item) ShellActions.ShowFile(item.Item.Executable);
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if (ItemOf(sender) is not { } item) return;
        if (!MessageWindow.Confirm(Owner, $"移除“{item.Name}”？", $"它指向的文件已经不存在：\n{item.Item.Executable}\n\n登记信息会先备份，可以在恢复中心还原。", "移除")) return;
        if (await ViewModel.RemoveAsync(item) is { Length: > 0 } error) MessageWindow.Show(Owner, "没有移除", error);
    }
}
