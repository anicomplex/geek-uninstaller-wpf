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
        ThemeManager.ApplyFrame(this);
        Owner = owner;
        Heading.Text = heading;
        Names.ItemsSource = rows.ToList();
        Go.Content = action;
        Restore.IsChecked = App.Settings.CreateRestorePoint;
        Backup.IsChecked = App.Settings.FullBackup;
    }

    private static string BackupNote => "完整备份会先复制一份，占用和软件差不多的空间，"
        + (App.Settings.BackupDays == 0 ? "一直保留到你删除。" : $"{App.Settings.BackupDays} 天后自动删除。") + "备份做不完整的软件不会卸载。";

    /// <summary>卸载单个程序前的选项。设置为不询问时直接返回默认选择。</summary>
    public static UninstallOptions? ForSingle(Window owner, InstalledApp app)
    {
        var s = App.Settings;
        // 只登记了静默卸载命令的，运行后不会再有任何提示，始终先问一声。
        var quietOnly = app.UninstallString is null && !app.IsMsi;
        if (!s.AskBeforeUninstall && !quietOnly)
            return new UninstallOptions { CreateRestorePoint = s.CreateRestorePoint, FullBackup = s.FullBackup, UseRecycleBin = s.UseRecycleBin };

        var window = new ConfirmWindow(owner, $"卸载“{app.Name}”", [new Row(app.Name, app.Version)], "卸载");
        foreach (var box in new[] { window.Silent, window.Clean, window.Force }) box.Visibility = Visibility.Collapsed;
        window.DontAsk.Visibility = quietOnly ? Visibility.Collapsed : Visibility.Visible;
        window.Hint.Text = (quietOnly ? "这个程序只提供静默卸载，开始后不会再弹出确认窗口。" : "") + BackupNote;
        if (window.ShowDialog() != true) return null;
        if (window.DontAsk.IsChecked == true)
        {
            s.AskBeforeUninstall = false;
            s.CreateRestorePoint = window.Restore.IsChecked == true;
            s.FullBackup = window.Backup.IsChecked == true;
            App.SaveSettings();
        }
        return window.BuildOptions();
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
        window.Hint.Text = (missing > 0 ? $"{missing} 个程序的卸载程序已缺失，会跳过，结束后可以强制卸载。" : "") + (manual > 0 ? $"其中 {manual} 个程序无法静默卸载，会依次弹出各自的卸载窗口。" : "") + DeleteNote + "\n" + BackupNote
            + (apps.Any(a => a.Kind == AppKind.Store) ? "商店应用不备份，需要时从商店重新安装。" : "");
        if (apps.All(a => a.Kind == AppKind.Store))
            foreach (var box in new[] { window.Silent, window.Clean, window.Restore, window.Backup }) { box.Visibility = Visibility.Collapsed; box.IsChecked = false; }
        if (apps.All(a => a.Kind == AppKind.Store)) window.Hint.Text = "应用和它的数据会从当前账户中删除，不做备份，需要时从商店重新安装。";
        // 这里的选择只对这一次有效，默认值在设置里改。
        return window.ShowDialog() == true ? window.BuildOptions() : null;
    }

    public static UninstallOptions? ForRogue(Window owner, IReadOnlyList<RogueFinding> findings)
    {
        var window = new ConfirmWindow(owner, $"清理 {findings.Count} 项", findings.Select(f => new Row(f.Title, f.Rule.Category)), "开始清理");
        window.Silent.IsChecked = true;
        window.Clean.IsChecked = true;
        window.Clean.Visibility = Visibility.Collapsed;
        window.Force.IsChecked = true;
        window.Backup.IsChecked = false;
        window.Backup.Visibility = Visibility.Collapsed;
        window.Hint.Text = "先结束相关进程，再运行自带的卸载程序，最后清除服务、计划任务、启动项和残留文件。" + DeleteNote;
        return window.ShowDialog() == true ? window.BuildOptions() with { KillProcesses = true } : null;
    }

    private UninstallOptions BuildOptions() => new()
    {
        Silent = Silent.IsChecked == true,
        AutoClean = Clean.IsChecked == true,
        ForceOnFailure = Force is { Visibility: Visibility.Visible, IsChecked: true },
        CreateRestorePoint = Restore.IsChecked == true,
        FullBackup = Backup.IsChecked == true,
        UseRecycleBin = App.Settings.UseRecycleBin,
    };

    private void OnGo(object sender, RoutedEventArgs e) => DialogResult = true;
}
