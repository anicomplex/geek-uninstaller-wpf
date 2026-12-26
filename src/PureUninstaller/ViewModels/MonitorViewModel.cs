using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

public sealed class RecordViewModel(InstallRecord record, InstalledApp? app)
{
    public InstallRecord Record { get; } = record;
    /// <summary>记录对应的程序；已经卸载时为 null。</summary>
    public InstalledApp? App { get; } = app;

    public string Title => Record.Name;
    public bool IsInstalled => App is not null;
    public string State => IsInstalled ? "已安装" : "未在程序列表中";
    public string ActionText => IsInstalled ? "卸载" : "清理残留";
    public string Summary
    {
        get
        {
            var sure = Record.Items.Where(i => i.Confidence == Confidence.High).ToList();
            var parts = new List<string> { Record.FinishedAt.ToString("yyyy-MM-dd HH:mm") };
            void Count(string text, params LeftoverKind[] kinds)
            {
                var n = sure.Count(i => kinds.Contains(i.Kind));
                if (n > 0) parts.Add($"{n} 个{text}");
            }
            Count("文件夹", LeftoverKind.Folder);
            Count("文件", LeftoverKind.File);
            Count("注册表项", LeftoverKind.RegistryKey, LeftoverKind.RegistryValue);
            Count("服务", LeftoverKind.Service);
            Count("计划任务", LeftoverKind.ScheduledTask);
            var unsure = Record.Items.Count - sure.Count;
            if (unsure > 0) parts.Add($"{unsure} 项待核对");
            if (PathUtil.FormatSize(sure.Sum(i => i.SizeBytes)) is { Length: > 0 } size) parts.Add(size);
            return string.Join(" · ", parts);
        }
    }

    public string Details => string.Join("\n", Record.Items
        .Select(i => $"{(i.Confidence == Confidence.Low ? "[待核对] " : "")}{LeftoverItemViewModel.KindName(i.Kind)}  {i.Path}{(i.ValueName is null ? "" : $" → {i.ValueName}")}")
        .Concat(Record.Notes.Select(n => "[说明] " + n)));
}

public sealed class MonitorViewModel : ObservableObject
{
    private InstallSnapshot? _before;
    private string _installer = "";
    private CancellationTokenSource? _work;

    public ObservableCollection<RecordViewModel> Records { get; } = [];

    /// <summary>正在拍摄快照。</summary>
    public bool IsBusy { get; private set { if (Set(ref field, value)) RaiseState(); } }
    /// <summary>已有安装前的快照，等待用户装完。</summary>
    public bool IsRecording { get; private set { if (Set(ref field, value)) RaiseState(); } }
    public bool IsIdle => !IsBusy && !IsRecording;
    public bool IsActive => !IsIdle;
    public bool CanFinish => IsRecording && !IsBusy;
    public string Headline { get; private set => Set(ref field, value); } = "";
    public string Status { get; private set => Set(ref field, value); } = "";
    public string EmptyText { get; private set => Set(ref field, value); } = "";

    private void RaiseState()
    {
        OnPropertyChanged(nameof(IsIdle));
        OnPropertyChanged(nameof(IsActive));
        OnPropertyChanged(nameof(CanFinish));
    }

    public async Task LoadAsync()
    {
        var items = await Task.Run(() =>
        {
            var apps = RegistryAppProvider.GetApps();
            return InstallRecordStore.Default.Load().Select(r => new RecordViewModel(r, apps.FirstOrDefault(r.BelongsTo))).ToList();
        });
        Records.Clear();
        items.ForEach(Records.Add);
        EmptyText = Records.Count == 0 ? "还没有安装记录" : "";
    }

    /// <summary>拍摄安装前的快照，然后启动安装程序（<paramref name="installer"/> 为空时由用户自己安装）。</summary>
    /// <returns>出错原因；成功或取消时为空。</returns>
    public async Task<string> StartAsync(string installer)
    {
        _installer = installer;
        var name = installer.Length > 0 ? Compat.FileName(installer) : "";
        Headline = "正在记录安装前的状态";
        if (await TakeAsync(null) is not { } before) return "";
        _before = before;
        IsRecording = true;
        Headline = name.Length > 0 ? $"正在监控 {name}" : "正在监控";
        Status = name.Length > 0
            ? "请在弹出的安装窗口里完成安装，全部装完后点“生成记录”。"
            : "现在可以去安装软件了，全部装完后点“生成记录”。";
        if (name.Length == 0) return "";

        try
        {
            var process = Process.Start(new ProcessStartInfo(installer) { UseShellExecute = true, WorkingDirectory = Path.GetDirectoryName(installer) });
            if (process is not null) _ = WatchAsync(process, before);
            return "";
        }
        catch (Exception e) when (e is Win32Exception or IOException or InvalidOperationException)
        {
            Reset();
            Log.Warn($"无法启动安装程序：{e.Message}");
            return e.Message;
        }
    }

    private async Task WatchAsync(Process process, InstallSnapshot session)
    {
        using (process)
        {
            try { await Task.Run(process.WaitForExit); }
            catch (Exception e) when (e is Win32Exception or InvalidOperationException) { return; }
        }
        // 很多安装程序会再启动一个进程继续安装，所以只提示，不自动结束。
        if (ReferenceEquals(_before, session) && CanFinish) Status = "安装程序已退出。确认安装已经全部完成后，点“生成记录”。";
    }

    public async Task<InstallRecord?> FinishAsync()
    {
        if (_before is not { } before || IsBusy) return null;
        var (oldHeadline, oldStatus) = (Headline, Status);
        Headline = "正在对比安装前后的变化";
        if (await TakeAsync(before) is not { } after)
        {
            (Headline, Status) = (oldHeadline, oldStatus);
            return null;
        }
        var record = await Task.Run(() =>
        {
            var result = InstallMonitor.Analyze(before, after, _installer, SystemLayout.Current, SafetyGuard.Current);
            if (result.Items.Count > 0 || result.AppIds.Count > 0) InstallRecordStore.Default.Save(result);
            return result;
        });
        Log.Info($"安装监控：{record.Name}，记录 {record.Items.Count} 项");
        Reset();
        await LoadAsync();
        return record;
    }

    private async Task<InstallSnapshot?> TakeAsync(InstallSnapshot? baseline)
    {
        _work = new CancellationTokenSource();
        var ct = _work.Token;
        IsBusy = true;
        try
        {
            var progress = new Progress<string>(s => { if (IsBusy) Status = s; });
            return await Task.Run(() => InstallSnapshot.Take(SystemLayout.Current, SafetyGuard.Current, RegistryAppProvider.GetApps, InstallSnapshot.FixedDrives(), baseline, progress, ct), ct);
        }
        catch (OperationCanceledException) { return null; }
        finally { IsBusy = false; }
    }

    /// <summary>放弃本次监控。不影响正在运行的安装程序。</summary>
    public void Cancel()
    {
        _work?.Cancel();
        Reset();
    }

    private void Reset()
    {
        _before = null;
        IsRecording = false;
    }
}
