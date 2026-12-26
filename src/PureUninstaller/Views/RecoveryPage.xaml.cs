using System.IO;
using System.Windows;
using System.Windows.Controls;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class RecoveryPage : UserControl
{
    private readonly RecoveryViewModel _vm = new();

    public RecoveryPage()
    {
        InitializeComponent();
        DataContext = _vm;
        IsVisibleChanged += async (_, e) => { if (e.NewValue is true) await _vm.LoadAsync(); };
    }

    private Window Owner => Window.GetWindow(this)!;
    private static RecoverySession? SessionOf(object sender) => ((sender as FrameworkElement)?.DataContext as SessionViewModel)?.Session;

    private async void OnView(object sender, RoutedEventArgs e)
    {
        if (SessionOf(sender) is not { } session) return;
        var window = new RestoreWindow(session) { Owner = Owner };
        window.ShowDialog();
        await _vm.LoadAsync();
        if (window.Changed && Owner is MainWindow main) await main.RefreshAfterChangeAsync();
    }

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (SessionOf(sender) is { } session) ShellActions.OpenFolder(session.Folder);
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (SessionOf(sender) is not { } session) return;
        if (!MessageWindow.Confirm(Owner, "删除这份备份？", "删除后，这次操作里的注册表项、服务和计划任务就不能再还原。回收站里的文件不受影响。", "删除备份", danger: true)) return;
        try { RecoveryCenter.Default.Delete(session); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(Owner, "备份没有删除", ex.Message); }
        await _vm.LoadAsync();
    }
}
