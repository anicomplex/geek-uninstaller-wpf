using System.Windows;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

/// <summary>把进度窗口、残留确认和强制删除串成完整流程。</summary>
public static class UninstallFlow
{
    /// <returns>是否全部完成。</returns>
    public static async Task<bool> RunAsync(Window owner, string title, IEnumerable<UninstallJob> jobs, UninstallOptions options)
    {
        var vm = new ProgressViewModel(title, jobs, options);
        var window = new ProgressWindow(vm) { Owner = owner };
        window.ShowDialog();

        if (window.ReviewLeftovers) new LeftoverWindow(vm.PendingLeftovers) { Owner = owner }.ShowDialog();
        if (owner is MainWindow main) await main.RefreshAfterChangeAsync();
        if (window.ForceUnfinished) await ForceAsync(owner, vm.UnfinishedApps);
        return vm.Jobs.All(j => j.Status == JobStatus.Succeeded);
    }

    public static Task<bool> ForceAsync(Window owner, IEnumerable<InstalledApp> apps)
    {
        var list = apps.ToList();
        return RunAsync(owner, list.Count == 1 ? $"强制删除 {list[0].Name}" : $"强制删除 {list.Count} 个程序",
            list.Select(a => new UninstallJob { App = a }),
            new UninstallOptions { ForceOnly = true, UseRecycleBin = App.Settings.UseRecycleBin });
    }
}
