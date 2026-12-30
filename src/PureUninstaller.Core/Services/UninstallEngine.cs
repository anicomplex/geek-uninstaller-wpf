using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public enum JobStatus { Pending, Running, Scanning, Cleaning, Succeeded, NeedsConfirmation, Failed, Skipped, Cancelled }

public sealed record UninstallOptions
{
    /// <summary>安装包支持时使用静默参数。</summary>
    public bool Silent { get; init; }
    /// <summary>自动删除高置信度残留；为 false 时留给用户确认。</summary>
    public bool AutoClean { get; init; }
    /// <summary>自带的卸载程序缺失、失败或没有卸干净时，直接清除程序文件与注册信息。</summary>
    public bool ForceOnFailure { get; init; }
    /// <summary>不运行自带的卸载程序，直接强制卸载。</summary>
    public bool ForceOnly { get; init; }
    /// <summary>卸载前结束程序目录下的进程。</summary>
    public bool KillProcesses { get; init; }
    public bool CreateRestorePoint { get; init; }
    /// <summary>运行卸载程序前完整备份软件。备份做不完整时不卸载。</summary>
    public bool FullBackup { get; init; }
    public bool UseRecycleBin { get; init; } = true;
    public TimeSpan SilentTimeout { get; init; } = TimeSpan.FromMinutes(10);
}

public sealed class UninstallJob
{
    public InstalledApp? App { get; init; }
    public RogueFinding? Finding { get; init; }
    public string Title => App?.Name ?? Finding?.Title ?? "";

    public JobStatus Status { get; internal set; }
    public string Message { get; internal set; } = "";
    public List<LeftoverItem> Leftovers { get; internal set; } = [];
    public List<RemovalResult> Removed { get; } = [];
    /// <summary>卸载前做的完整备份。残留处理完后要调用 <see cref="AppBackupStore.Running.Settle"/>。</summary>
    public AppBackupStore.Running? Backup { get; internal set; }
    /// <summary>没有等到卸载程序结束，它可能还在运行。</summary>
    public bool StillRunning { get; internal set; }
    internal CancellationTokenSource Skip { get; } = new();

    /// <summary>不再等待当前卸载程序（不会终止它）。</summary>
    public void SkipWaiting() => Skip.Cancel();
}

/// <summary>按顺序执行一组卸载任务。单个卸载、批量卸载和流氓软件清理共用这一套流程。</summary>
public sealed class UninstallEngine(SystemLayout layout, SafetyGuard guard, IUninstallRunner runner, Func<List<InstalledApp>> getInstalledApps)
{
    public Func<string, CancellationToken, Task<(bool Ok, string Message)>> RemoveStoreApp { get; init; } = StoreAppProvider.RemoveAsync;
    public Func<string, string?> CreateRestorePoint { get; init; } = RestorePoint.Create;
    public string BackupRoot { get; init; } = AppPaths.BackupFolder;
    public AppBackupStore Backups { get; init; } = AppBackupStore.Default;
    /// <summary>安装监控留下的记录，用来补充残留扫描。</summary>
    public Func<InstalledApp, IReadOnlyCollection<InstalledApp>, IEnumerable<LeftoverItem>> RecordedItems { get; init; } = (_, _) => [];

    /// <summary>本次运行产生的备份目录。</summary>
    public string? BackupFolder { get; private set; }

    public event Action<UninstallJob>? JobChanged;
    public event Action<string>? LogLine;

    public async Task RunAsync(IReadOnlyList<UninstallJob> jobs, UninstallOptions options, CancellationToken cancel)
    {
        if (options.CreateRestorePoint)
        {
            Say("正在创建系统还原点，可能需要一分钟…");
            var error = await Task.Run(() => CreateRestorePoint("净卸：卸载程序之前"), CancellationToken.None);
            Say(error is null ? "系统还原点已就绪（24 小时内已有还原点时，系统会沿用它）" : $"未能创建还原点：{error}（继续执行）");
        }

        var remover = new LeftoverRemover(layout, guard) { UseRecycleBin = options.UseRecycleBin, BackupRoot = BackupRoot };
        foreach (var job in jobs)
        {
            if (cancel.IsCancellationRequested)
            {
                Set(job, JobStatus.Cancelled, "已取消");
                continue;
            }
            Say($"—— {job.Title} ——");
            try
            {
                if (!options.FullBackup || job.App is not { Kind: AppKind.Desktop } app) await RunJobAsync(job, options, remover, cancel);
                else if (await BackUpAsync(job, app, options, cancel))
                {
                    try { await RunJobAsync(job, options, remover, cancel); }
                    finally { await FinishBackupAsync(job, app, options); }
                }
            }
            catch (OperationCanceledException) { Set(job, JobStatus.Cancelled, "已取消"); }
            catch (Exception e)
            {
                Log.Error($"处理 {job.Title} 时出错", e);
                Set(job, JobStatus.Failed, e.Message);
            }
            Say($"{job.Title}：{job.Message}");
            BackupFolder = remover.BackupFolder;
        }
    }

    private async Task<bool> BackUpAsync(UninstallJob job, InstalledApp app, UninstallOptions options, CancellationToken cancel)
    {
        Set(job, JobStatus.Scanning, "正在完整备份…");
        var watch = System.Diagnostics.Stopwatch.StartNew();
        try
        {
            job.Backup = await Task.Run(() =>
            {
                // 软件还在运行时，复制到的数据可能只写了一半。
                if (options.KillProcesses) KillAppProcesses(app);
                var installed = getInstalledApps();
                return Backups.Create(app, installed, RecordedItems(app, installed), cancel,
                    (done, total) => Set(job, JobStatus.Scanning, $"正在完整备份… {PathUtil.FormatSize(done)} / {PathUtil.FormatSize(total)}"));
            }, cancel);
            Say($"完整备份已就绪：{job.Backup.FileCount} 个文件，用时 {watch.Elapsed.TotalSeconds:0.0} 秒");
            return true;
        }
        catch (BackupException e)
        {
            Set(job, JobStatus.Skipped, $"没有卸载，因为不能完整备份：{e.Message}");
            return false;
        }
    }

    private async Task FinishBackupAsync(UninstallJob job, InstalledApp app, UninstallOptions options)
    {
        var backup = job.Backup!;
        var (status, message) = (job.Status, job.Message);
        try
        {
            Set(job, JobStatus.Scanning, "正在核对备份…");
            // 卸载没有进行，软件还在，不需要备份。
            if (!job.StillRunning && !options.ForceOnly && await Task.Run(() => backup.IsUntouched))
            {
                job.Backup = null;
                await Task.Run(backup.Discard);
                Set(job, status, message);
                return;
            }
            var saved = await Task.Run(backup.Complete);
            Say($"完整备份已保存：{saved.FileCount} 个文件，{PathUtil.FormatSize(saved.SizeBytes)}，注册表 {saved.KeyCount} 项");
            if (saved.Missing.Count > 0) Say($"有 {saved.Missing.Count} 处文件变化不在备份里：{string.Join("；", saved.Missing.Take(5))}");
            Set(job, status, message + "，已完整备份");
        }
        catch (Exception e)
        {
            Log.Error($"保存 {app.Name} 的完整备份时出错", e);
            Set(job, status, message + $"，但完整备份没有保存好：{e.Message}");
        }
    }

    private async Task RunJobAsync(UninstallJob job, UninstallOptions options, LeftoverRemover remover, CancellationToken cancel)
    {
        var rogue = job.Finding is not null;
        if (rogue) KillRogueProcesses(job.Finding!);

        var uninstalled = true;
        var note = "";
        if (job.App is { } app)
        {
            if (app.Kind == AppKind.Store)
            {
                Set(job, JobStatus.Running, "正在移除商店应用…");
                var (ok, message) = await RemoveStoreApp(app.PackageFullName!, cancel);
                Set(job, ok ? JobStatus.Succeeded : JobStatus.Failed, ok ? "已移除" : $"移除失败：{message}");
                return;
            }

            if (options.KillProcesses) await Task.Run(() => KillAppProcesses(app), CancellationToken.None);
            if (!options.ForceOnly) (uninstalled, note) = await RunUninstallerAsync(job, app, options);
            else uninstalled = false;

            if (!uninstalled && !options.ForceOnFailure && !options.ForceOnly)
            {
                var status = job.Skip.IsCancellationRequested ? JobStatus.Skipped : JobStatus.NeedsConfirmation;
                Set(job, status, note);
                return;
            }
            if (!uninstalled && job.Skip.IsCancellationRequested && !options.ForceOnly)
            {
                // 用户跳过等待时卸载程序可能还开着，这时强制删文件会和它冲突。
                Set(job, JobStatus.Skipped, note);
                return;
            }
        }

        Set(job, JobStatus.Scanning, "正在扫描残留…");
        var forced = job.App is not null && !uninstalled;
        if (forced) await Task.Run(() => KillAppProcesses(job.App!), CancellationToken.None);
        job.Leftovers = await Task.Run(() => FindLeftovers(job, cancel), cancel);

        if (!options.AutoClean && !rogue)
        {
            Set(job, JobStatus.Succeeded, forced && job.Leftovers.Count == 0 ? "没有找到相关的文件和注册信息" : Summary(forced ? "待确认要删除的内容" : "已卸载", job.Leftovers.Count, 0));
            return;
        }

        var targets = job.Leftovers.Where(i => i.Confidence == Confidence.High).ToList();
        if (targets.Count > 0)
        {
            Set(job, JobStatus.Cleaning, $"正在清理 {targets.Count} 项残留…");
            var results = await Task.Run(() => remover.Remove(targets, new Forward(Say)), CancellationToken.None);
            job.Removed.AddRange(results);
            job.Leftovers = job.Leftovers.Except(results.Where(r => r.Ok).Select(r => r.Item)).ToList();
        }

        var failed = job.Removed.Count(r => !r.Ok);
        var entryRemains = job.App?.RegistryKey?.Exists() == true;
        var reboot = job.Removed.Any(r => r.Status == RemovalStatus.PendingReboot) ? "，部分文件重启后删除" : "";
        var verb = forced ? "已强制卸载" : job.App is null ? "已清理" : "已卸载";
        if (failed > 0 || entryRemains)
            Set(job, JobStatus.Failed, $"未完全清除：{(entryRemains ? "卸载条目仍在；" : "")}{failed} 项删除失败{reboot}");
        else
            Set(job, JobStatus.Succeeded, Summary(verb, job.Leftovers.Count, job.Removed.Count(r => r.Ok)) + reboot);
    }

    private static string Summary(string verb, int left, int removed) =>
        (verb == "已清理" ? $"已清理 {removed} 项" : verb + (removed > 0 ? $"，清理 {removed} 项残留" : "")) + (left > 0 ? $"，另有 {left} 项待确认" : "");

    private async Task<(bool Uninstalled, string Note)> RunUninstallerAsync(UninstallJob job, InstalledApp app, UninstallOptions options)
    {
        var command = UninstallCommandBuilder.Build(app, options.Silent);
        if (command is null) return (false, "该程序没有提供卸载命令，可使用强制卸载");
        if (Compat.IsPathFullyQualified(command.Command.FileName) && !File.Exists(command.Command.FileName))
            return (false, "卸载程序文件已丢失，可使用强制卸载");

        bool IsGone() => app.RegistryKey?.Exists() != true;
        Set(job, JobStatus.Running, command.IsSilent ? "正在静默卸载…" : "请在弹出的卸载窗口中完成操作…");
        Say($"运行：{command.Command}");

        RunResult result;
        for (var attempt = 0; ; attempt++)
        {
            result = await runner.RunAsync(command.Command, IsGone, command.IsSilent ? options.SilentTimeout : null, job.Skip.Token);
            // 1618：系统正在执行另一个 MSI 安装，稍等重试。
            if (command.Type != InstallerType.Msi || result is not { Outcome: RunOutcome.Exited, ExitCode: 1618 } || attempt >= 5) break;
            Set(job, JobStatus.Running, "另一个安装正在进行，等待重试…");
            try { await Task.Delay(TimeSpan.FromSeconds(10), job.Skip.Token); } catch (OperationCanceledException) { break; }
        }

        job.StillRunning = result.Outcome is RunOutcome.SkippedByUser or RunOutcome.TimedOut;
        switch (result.Outcome)
        {
            case RunOutcome.FailedToStart: return (false, $"无法启动卸载程序：{result.Message}");
            case RunOutcome.SkippedByUser: return (IsGone(), "已跳过等待");
            case RunOutcome.TimedOut: return (IsGone(), "静默卸载超时，卸载程序可能在等待操作");
        }

        // 个别卸载程序退出后还要过一会儿才删除注册表项。
        for (var i = 0; i < 10 && !IsGone(); i++) await Task.Delay(300);
        if (IsGone()) return (true, "");
        return (false, result.ExitCode switch
        {
            1602 => "已在卸载程序中取消",
            0 => "卸载程序已退出，但程序仍在列表中，可能取消了操作",
            var code => $"卸载程序返回错误码 {code}，程序仍在列表中",
        });
    }

    private List<LeftoverItem> FindLeftovers(UninstallJob job, CancellationToken ct)
    {
        var installed = getInstalledApps();
        var items = new List<LeftoverItem>();
        if (job.App is { } app)
        {
            items.AddRange(new LeftoverScanner(layout, guard).Scan(app, installed, ct));
            items.AddRange(RecordedItems(app, installed));
        }
        if (job.Finding is { } finding)
        {
            // 官方卸载程序可能已经删掉了一部分；不能碰仍有其他程序安装在内的目录。
            items.AddRange(finding.Traces.Where(t => t.Kind != LeftoverKind.Folder
                || Directory.Exists(t.Path) && !installed.Any(a => a.Id != job.App?.Id && a.InstallLocation is { } dir && PathUtil.SameOrInside(dir, t.Path))));
        }
        return LeftoverScanner.RemoveNested(items.GroupBy(i => i.Identity).Select(g => g.MaxBy(i => i.Confidence)!));
    }

    private void KillAppProcesses(InstalledApp app)
    {
        if (new LeftoverScanner(layout, guard).GetInstallDirectory(app) is { } dir && guard.CanDeleteFolder(dir))
            ProcessService.KillWhere(p => PathUtil.IsInside(p.Path, dir), Say);
    }

    private void KillRogueProcesses(RogueFinding finding)
    {
        if (finding.RunningProcesses.Count > 0)
            ProcessService.KillWhere(p => finding.RunningProcesses.Contains(p.Path, StringComparer.OrdinalIgnoreCase), Say);
    }

    private void Set(UninstallJob job, JobStatus status, string message)
    {
        job.Status = status;
        job.Message = message;
        JobChanged?.Invoke(job);
    }

    private void Say(string line)
    {
        Log.Info(line);
        LogLine?.Invoke(line);
    }

    private sealed class Forward(Action<string> action) : IProgress<string>
    {
        public void Report(string value) => action(value);
    }
}

public static class RestorePoint
{
    /// <summary>创建系统还原点。成功返回 null，否则返回原因。</summary>
    public static string? Create(string description)
    {
        try
        {
            var info = new NativeMethods.RESTOREPOINTINFO { dwEventType = 100, dwRestorePtType = 1 /* APPLICATION_UNINSTALL */, szDescription = description };
            if (!NativeMethods.SRSetRestorePointW(ref info, out var status))
                return status.nStatus switch { 1058 => "系统保护未开启", 0 => "系统还原服务不可用", var code => $"错误码 {code}" };
            info.dwEventType = 101;
            info.llSequenceNumber = status.llSequenceNumber;
            NativeMethods.SRSetRestorePointW(ref info, out _);
            return null;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return "系统不支持"; }
    }
}
