using System.Windows;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class ConfirmWindow : Window
{
    public sealed record Row(string Name, string Note);

    private ConfirmWindow(Window owner, string heading, IEnumerable<Row> rows, string action)
    {
        InitializeComponent();
        ThemeManager.ApplyTitleBar(this);
        Owner = owner;
        Heading.Text = heading;
        Names.ItemsSource = rows.ToList();
        Go.Content = action;
        Restore.IsChecked = App.Settings.CreateRestorePoint;
    }

    private static string DeleteNote => App.Settings.UseRecycleBin
        ? "文件移入回收站，注册表删除前会自动备份。" : "文件会永久删除（设置中已关闭回收站），注册表删除前会自动备份。";

    public static UninstallOptions? ForBatch(Window owner, IReadOnlyList<InstalledApp> apps)
    {
        var rows = apps.Select(a => new Row(a.Name, UninstallCommandBuilder.IsUninstallerMissing(a) ? "卸载程序缺失" : UninstallCommandBuilder.SupportsSilent(a) ? "支持静默" : "需要手动确认")).ToList();
        var manual = rows.Count(r => r.Note == "需要手动确认");
        var window = new ConfirmWindow(owner, $"批量卸载 {apps.Count} 个程序", rows, "开始卸载");
        window.Silent.IsChecked = App.Settings.SilentBatch;
        window.Clean.IsChecked = App.Settings.AutoCleanBatch;
        window.Force.Visibility = Visibility.Collapsed;
        var missing = rows.Count(r => r.Note == "卸载程序缺失");
        window.Hint.Text = (missing > 0 ? $"{missing} 个程序的卸载程序已缺失，会跳过，结束后可以强制删除。" : "") + (manual > 0 ? $"其中 {manual} 个程序无法静默卸载，会依次弹出各自的卸载窗口。" : "") + DeleteNote;
        if (apps.All(a => a.Kind == AppKind.Store))
            foreach (var box in new[] { window.Silent, window.Clean, window.Restore }) { box.Visibility = Visibility.Collapsed; box.IsChecked = false; }
        if (window.ShowDialog() != true) return null;

        if (apps.Any(a => a.Kind == AppKind.Desktop))
        {
            App.Settings.SilentBatch = window.Silent.IsChecked == true;
            App.Settings.AutoCleanBatch = window.Clean.IsChecked == true;
            App.Settings.CreateRestorePoint = window.Restore.IsChecked == true;
            App.SaveSettings();
        }
        return window.BuildOptions();
    }

    public static UninstallOptions? ForRogue(Window owner, IReadOnlyList<RogueFinding> findings)
    {
        var window = new ConfirmWindow(owner, $"清理 {findings.Count} 项", findings.Select(f => new Row(f.Title, f.Rule.Category)), "开始清理");
        window.Silent.IsChecked = true;
        window.Clean.IsChecked = true;
        window.Clean.Visibility = Visibility.Collapsed;
        window.Force.IsChecked = true;
        window.Hint.Text = "先结束相关进程，再运行自带的卸载程序，最后清除服务、计划任务、启动项和残留文件。" + DeleteNote;
        return window.ShowDialog() == true ? window.BuildOptions() with { KillProcesses = true } : null;
    }

    private UninstallOptions BuildOptions() => new()
    {
        Silent = Silent.IsChecked == true,
        AutoClean = Clean.IsChecked == true,
        ForceOnFailure = Force is { Visibility: Visibility.Visible, IsChecked: true },
        CreateRestorePoint = Restore.IsChecked == true,
        UseRecycleBin = App.Settings.UseRecycleBin,
    };

    private void OnGo(object sender, RoutedEventArgs e) => DialogResult = true;
}
