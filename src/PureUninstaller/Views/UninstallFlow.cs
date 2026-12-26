using System.Windows;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

/// <summary>把进度窗口、残留确认和强制卸载串成完整流程。</summary>
public static class UninstallFlow
{
    /// <summary>卸载单个程序：先处理需要额外确认的情况。</summary>
    public static async Task UninstallAsync(Window owner, InstalledApp app)
    {
        if (app.Kind == AppKind.Store)
        {
            if (!MessageWindow.Confirm(owner, $"移除“{app.Name}”？", "应用和它的数据会从当前账户中删除。", "移除")) return;
        }
        else if (UninstallCommandBuilder.IsUninstallerMissing(app))
        {
            if (MessageWindow.Confirm(owner, $"“{app.Name}”的卸载程序不可用", "它自带的卸载程序缺失。可以改用强制卸载：直接查找并删除它的文件和注册信息，删除前会让你确认清单。", "强制卸载"))
                await ForceAsync(owner, [app]);
            return;
        }
        var options = app.Kind == AppKind.Store ? new UninstallOptions() : ConfirmWindow.ForSingle(owner, app);
        if (options is not null) await RunAsync(owner, $"卸载 {app.Name}", [new UninstallJob { App = app }], options);
    }

    /// <returns>是否全部完成。</returns>
    public static async Task<bool> RunAsync(Window owner, string title, IEnumerable<UninstallJob> jobs, UninstallOptions options)
    {
        var vm = new ProgressViewModel(title, jobs, options);
        var window = new ProgressWindow(vm) { Owner = owner };
        window.ShowDialog();

        if (window.ReviewLeftovers) new LeftoverWindow(vm.PendingLeftovers) { Owner = owner }.ShowDialog();
        if (window.ForceUnfinished)
        {
            // 前面已经有备份的，强制卸载时不再备份第二份。
            var backed = vm.Jobs.Where(j => j.Job.Backup is not null).Select(j => j.Job.App!.Id).ToHashSet();
            foreach (var group in vm.UnfinishedApps.ToLookup(a => backed.Contains(a.Id)))
                await ForceAsync(owner, group, options with { CreateRestorePoint = false, FullBackup = options.FullBackup && !group.Key });
        }
        // 残留是否删除要等用户确认完才知道，这时再收尾。卸载程序还没结束的不动。
        foreach (var backup in vm.Jobs.Where(j => !j.Job.StillRunning).Select(j => j.Job.Backup).OfType<AppBackupStore.Running>())
        {
            try { await Task.Run(backup.Settle); }
            catch (Exception e) when (e is System.IO.IOException or UnauthorizedAccessException) { Log.Warn($"完整备份收尾时出错：{e.Message}"); }
        }
        if (owner is MainWindow main) await main.RefreshAfterChangeAsync();
        if (window.ShowRecovery) (owner as MainWindow)?.ShowRecovery();
        return vm.Jobs.All(j => j.Status == JobStatus.Succeeded);
    }

    /// <param name="earlier">接着上一次卸载进行时沿用它的选择，否则按设置里的默认值。</param>
    public static Task<bool> ForceAsync(Window owner, IEnumerable<InstalledApp> apps, UninstallOptions? earlier = null)
    {
        var list = apps.ToList();
        return RunAsync(owner, list.Count == 1 ? $"强制卸载 {list[0].Name}" : $"强制卸载 {list.Count} 个程序",
            list.Select(a => new UninstallJob { App = a }),
            new UninstallOptions
            {
                ForceOnly = true, UseRecycleBin = App.Settings.UseRecycleBin,
                CreateRestorePoint = earlier?.CreateRestorePoint ?? App.Settings.CreateRestorePoint, FullBackup = earlier?.FullBackup ?? App.Settings.FullBackup,
            });
    }
}
