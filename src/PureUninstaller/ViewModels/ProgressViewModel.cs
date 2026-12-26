using System.Collections.ObjectModel;
using System.Windows;
using CommunityToolkit.Mvvm.ComponentModel;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.ViewModels;

public sealed partial class JobViewModel(UninstallJob job) : ObservableObject
{
    public UninstallJob Job { get; } = job;
    public string Title => Job.Title;
    [ObservableProperty] private JobStatus _status = job.Status;
    [ObservableProperty] private string _message = "等待中";

    public void Refresh()
    {
        Status = Job.Status;
        Message = Job.Message;
    }
}

public sealed partial class ProgressViewModel : ObservableObject
{
    private readonly CancellationTokenSource _cancel = new();
    private readonly UninstallOptions _options;
    private readonly UninstallEngine _engine;
    private JobViewModel? _current;

    public ProgressViewModel(string title, IEnumerable<UninstallJob> jobs, UninstallOptions options)
    {
        Title = title;
        _options = options;
        Jobs = new(jobs.Select(j => new JobViewModel(j)));
        _engine = new UninstallEngine(SystemLayout.Current, SafetyGuard.Current, new UninstallRunner(), RegistryAppProvider.GetApps);
        var dispatcher = Application.Current.Dispatcher;
        _engine.JobChanged += job => dispatcher.BeginInvoke(() => OnJobChanged(job));
        _engine.LogLine += line => dispatcher.BeginInvoke(() => LogText += line + Environment.NewLine);
    }

    public string Title { get; }
    public ObservableCollection<JobViewModel> Jobs { get; }

    [ObservableProperty] private bool _isRunning;
    [ObservableProperty] private string _headline = "准备中…";
    [ObservableProperty] private int _done;
    [ObservableProperty] private bool _canSkip;
    [ObservableProperty] private string _logText = "";
    [ObservableProperty] private int _leftoverCount;
    [ObservableProperty] private int _unfinishedCount;
    [ObservableProperty] private string? _backupFolder;
    [ObservableProperty] private bool _cancelRequested;

    public IReadOnlyList<LeftoverItem> PendingLeftovers => Jobs.SelectMany(j => j.Job.Leftovers).ToList();
    public IReadOnlyList<InstalledApp> UnfinishedApps => Jobs.Where(j => j.Status is JobStatus.NeedsConfirmation or JobStatus.Failed && j.Job.App is { Kind: AppKind.Desktop })
        .Select(j => j.Job.App!).ToList();

    public async Task RunAsync()
    {
        IsRunning = true;
        if (_options.CreateRestorePoint) Headline = "正在创建系统还原点…";
        try { await _engine.RunAsync(Jobs.Select(j => j.Job).ToList(), _options, _cancel.Token); }
        finally
        {
            foreach (var job in Jobs) job.Refresh();
            IsRunning = false;
            CanSkip = false;
        }
        Done = Jobs.Count;
        LeftoverCount = PendingLeftovers.Count;
        UnfinishedCount = UnfinishedApps.Count;
        BackupFolder = _engine.BackupFolder;
        var ok = Jobs.Count(j => j.Status == JobStatus.Succeeded);
        Headline = ok == Jobs.Count ? $"全部完成，共 {ok} 项" : $"完成 {ok} 项，{Jobs.Count - ok} 项未完成";
    }

    private void OnJobChanged(UninstallJob job)
    {
        var item = Jobs.First(j => ReferenceEquals(j.Job, job));
        item.Refresh();
        _current = item;
        if (!IsRunning) return;
        Done = Jobs.Count(j => j.Status is not (JobStatus.Pending or JobStatus.Running or JobStatus.Scanning or JobStatus.Cleaning));
        CanSkip = item.Status == JobStatus.Running && job.App?.Kind == AppKind.Desktop;
        Headline = $"正在处理第 {Jobs.IndexOf(item) + 1} / {Jobs.Count} 项：{item.Title}";
    }

    public void Skip() => _current?.Job.SkipWaiting();

    public void CancelRemaining()
    {
        CancelRequested = true;
        _cancel.Cancel();
    }
}
