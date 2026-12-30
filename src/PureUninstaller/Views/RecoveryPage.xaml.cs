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

    private static SessionViewModel? EntryOf(object sender) => (sender as FrameworkElement)?.DataContext as SessionViewModel;

    private void OnOpen(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is { } entry) ShellActions.OpenFolder(entry.Folder);
    }

    private async void OnRestoreApp(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { Saved: { } saved } row) return;
        if (AppBackupStore.Problem(saved) is { } problem) { MessageWindow.Show(Owner, "现在不能还原", problem + "。"); return; }
        var missing = saved.Missing.Count == 0 ? "" : $"\n\n卸载时还有 {saved.Missing.Count} 处变化不在备份里，还原后如果不能用，需要重新安装：\n{string.Join("\n", saved.Missing.Take(4))}";
        if (!MessageWindow.Confirm(Owner, $"还原“{saved.Name}”？", "会把程序文件、数据、快捷方式和注册表信息放回卸载之前的位置。已经存在的文件和设置不会覆盖，只有被卸载程序改写、之后没再变动的文件会换回原来的内容。" + missing, "还原")) return;
        var result = await _vm.RunAsync($"正在还原 {saved.Name}…", () => RecoveryCenter.Default.RestoreApp(AppBackupStore.Default, row.Entry));
        if (result is not null)
        {
            var kept = result.Kept > 0 ? $"，{result.Kept} 个原来就在，没有覆盖" : "";
            var restart = result.NeedsRestart ? "它带有系统服务，重启电脑后才能完全正常。" : "";
            var lost = result.Lost.Count == 0 ? "" : $"\n\n卸载后清理的残留里，有 {result.Lost.Count} 项找不回来，一般不影响使用：\n{string.Join("\n", result.Lost.Take(4))}";
            if (result.Ok) MessageWindow.Show(Owner, $"“{saved.Name}”已还原", $"放回 {result.Files} 个文件{kept}。{restart}{lost}");
            else MessageWindow.Show(Owner, "有内容没有还原", $"放回 {result.Files} 个文件{kept}，{result.Failed.Count} 项没有成功，可以再次还原：\n{string.Join("\n", result.Failed.Take(8))}");
        }
        await ReloadAsync();
    }

    private async void OnUndo(object sender, RoutedEventArgs e)
    {
        if (SessionOf(sender) is not { } session) return;
        var items = RecoveryCenter.Restorations(session);
        var list = string.Join("\n", items.Take(8).Select(i => i.ValueName is null ? i.Path : $"{i.Path} → {i.ValueName}")) + (items.Count > 8 ? $"\n等 {items.Count} 项" : "");
        if (!MessageWindow.Confirm(Owner, "把还原的内容重新清理掉？", list, "清理")) return;
        var problems = await _vm.RunAsync("正在清理…", () => RecoveryCenter.Default.Undo(session, RegistryAppProvider.GetApps(),
            new LeftoverRemover(SystemLayout.Current, SafetyGuard.Current) { UseRecycleBin = App.Settings.UseRecycleBin }));
        if (problems is { Count: > 0 }) MessageWindow.Show(Owner, "有内容没有清理", string.Join("\n", problems.Take(8)));
        await ReloadAsync();
    }

    private async Task ReloadAsync()
    {
        await _vm.LoadAsync();
        if (Owner is MainWindow main) await main.RefreshAfterChangeAsync();
    }

    private async void OnDelete(object sender, RoutedEventArgs e)
    {
        if (EntryOf(sender) is not { } entry) return;
        var note = entry.Saved is { } saved ? $"删除后不能再还原“{saved.Name}”。会释放 {PathUtil.FormatSize(saved.SizeBytes)} 空间。"
            : "删除后，这次清理掉的注册表项、服务和计划任务就不能再还原。回收站里的文件不受影响。";
        if (!MessageWindow.Confirm(Owner, entry.IsFull ? "删除这份备份？" : "删除这条清理记录？", note, entry.DeleteText, danger: true)) return;
        try
        {
            await _vm.RunAsync("正在删除…", () =>
            {
                RecoveryCenter.Default.Delete(AppBackupStore.Default, entry.Entry);
                return true;
            });
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(Owner, "没有删除", ex.Message); }
        await _vm.LoadAsync();
    }
}
