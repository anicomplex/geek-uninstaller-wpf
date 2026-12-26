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
        else if (app.UninstallString is null && !app.IsMsi)
        {
            // 只登记了静默卸载命令，运行后不会再有任何提示，先问一声。
            if (!MessageWindow.Confirm(owner, $"卸载“{app.Name}”？", "这个程序只提供静默卸载，开始后不会再弹出确认窗口。", "卸载")) return;
        }
        await UninstallFlow.RunAsync(owner, $"卸载 {app.Name}", [new UninstallJob { App = app }],
            new UninstallOptions { UseRecycleBin = App.Settings.UseRecycleBin });
    }

    /// <returns>是否全部完成。</returns>
    public static async Task<bool> RunAsync(Window owner, string title, IEnumerable<UninstallJob> jobs, UninstallOptions options)
    {
        var vm = new ProgressViewModel(title, jobs, options);
        var window = new ProgressWindow(vm) { Owner = owner };
        window.ShowDialog();

        if (window.ReviewLeftovers) new LeftoverWindow(vm.PendingLeftovers) { Owner = owner }.ShowDialog();
        if (owner is MainWindow main) await main.RefreshAfterChangeAsync();
        if (window.ShowRecovery) (owner as MainWindow)?.ShowRecovery();
        if (window.ForceUnfinished) await ForceAsync(owner, vm.UnfinishedApps);
        return vm.Jobs.All(j => j.Status == JobStatus.Succeeded);
    }

    public static Task<bool> ForceAsync(Window owner, IEnumerable<InstalledApp> apps)
    {
        var list = apps.ToList();
        return RunAsync(owner, list.Count == 1 ? $"强制卸载 {list[0].Name}" : $"强制卸载 {list.Count} 个程序",
            list.Select(a => new UninstallJob { App = a }),
            new UninstallOptions { ForceOnly = true, UseRecycleBin = App.Settings.UseRecycleBin });
    }
}
