using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class MonitorPage : UserControl
{
    public MonitorPage()
    {
        InitializeComponent();
        DataContext = ViewModel;
        IsVisibleChanged += async (_, e) => { if (e.NewValue is true && ViewModel.IsIdle) await ViewModel.LoadAsync(); };
    }

    public MonitorViewModel ViewModel { get; } = new();

    private Window Owner => Window.GetWindow(this)!;

    private async void OnStartManual(object sender, RoutedEventArgs e) => await ViewModel.StartAsync("");

    private async void OnStartFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择安装程序", Filter = "安装程序 (*.exe;*.msi)|*.exe;*.msi|所有文件 (*.*)|*.*" };
        if (dialog.ShowDialog(Owner) == true) await StartAsync(dialog.FileName);
    }

    public async Task StartAsync(string installer)
    {
        if (!ViewModel.IsIdle) return;
        if (await ViewModel.StartAsync(installer) is { Length: > 0 } error) MessageWindow.Show(Owner, "无法启动安装程序", error);
    }

    private async void OnFinish(object sender, RoutedEventArgs e)
    {
        if (await ViewModel.FinishAsync() is not { } record) return;
        if (record.Items.Count == 0 && record.AppIds.Count == 0)
        {
            MessageWindow.Show(Owner, "没有发现变化", "安装前后没有新增内容，所以没有生成记录。可能安装没有完成，或者软件原本就已安装。");
            return;
        }
        var sure = record.Items.Count(i => i.Confidence == Confidence.High);
        var unsure = record.Items.Count - sure;
        MessageWindow.Show(Owner, $"已记录“{record.Name}”的安装",
            $"确定属于它的内容有 {sure} 项。" + (unsure > 0 ? $"另有 {unsure} 项是安装期间新增、但不能确定归属的内容，卸载时默认不会勾选。" : "") + "\n\n以后卸载它时会自动参考这份记录。");
    }

    private void OnCancel(object sender, RoutedEventArgs e)
    {
        if (!ViewModel.IsRecording || MessageWindow.Confirm(Owner, "取消监控？", "不会生成这次安装的记录。正在运行的安装程序不受影响。", "取消监控", cancel: "继续监控")) ViewModel.Cancel();
    }

    private async void OnRemove(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RecordViewModel item) return;
        if (item.App is { } app) await UninstallFlow.UninstallAsync(Owner, app);
        else
        {
            var left = await Task.Run(() => InstallMonitor.Remaining(item.Record, RegistryAppProvider.GetApps(), SystemLayout.Current, SafetyGuard.Current));
            if (left.Count == 0) MessageWindow.Show(Owner, "没有残留", "记录里的内容都已经不在了，可以删除这条记录。");
            else new LeftoverWindow(left) { Owner = Owner }.ShowDialog();
        }
        await ViewModel.LoadAsync();
    }

    private async void OnDeleteRecord(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not RecordViewModel item) return;
        if (!MessageWindow.Confirm(Owner, $"删除“{item.Title}”的安装记录？", "软件本身不受影响，但以后卸载它时就没有这份记录可以参考了。", "删除记录")) return;
        InstallRecordStore.Default.Delete(item.Record);
        await ViewModel.LoadAsync();
    }
}
