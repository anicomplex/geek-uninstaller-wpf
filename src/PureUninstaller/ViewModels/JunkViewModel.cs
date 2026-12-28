using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

public sealed class JunkItemViewModel(JunkGroup group, bool isChecked) : ObservableObject
{
    public JunkGroup Data { get; } = group;
    public bool IsChecked { get; set => Set(ref field, value); } = isChecked;
    public bool CanClean => Data.Blocked.Length == 0;
    public string Title => Data.Title;
    public string Detail => Data.Detail;
    public string Blocked => Data.Blocked;
    public bool IsOptional => !Data.Recommended;
    public string Size => Data.Size > 0 ? JunkViewModel.Format(Data.Size) : "";
    public string Count => Data.Count > 0 ? $"{Data.Count:N0} {Data.Unit}" : "";
    public string Details => string.Join("\n", Data.Contents.Take(60)) + (Data.Contents.Count > 60 ? $"\n……共 {Data.Contents.Count} 项" : "");
    public string Group => Data.Section;
    public int Order => JunkCleaner.Sections.ToList().IndexOf(Data.Section);
}

public sealed class JunkViewModel : ObservableObject
{
    private readonly JunkCleaner _cleaner = new(SystemLayout.Current);
    /// <summary>用户改过的勾选，重新扫描后保留。</summary>
    private readonly Dictionary<string, bool> _choices = [];
    private CancellationTokenSource _stop = new();

    public JunkViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(JunkItemViewModel.Group)));
    }

    public ObservableCollection<JunkItemViewModel> Items { get; } = [];
    public ICollectionView View { get; }
    public bool IsBusy { get; set { Set(ref field, value); OnPropertyChanged(nameof(IsIdle)); } }
    public bool IsIdle => !IsBusy;
    public bool IsCleaning { get; private set; }
    public bool HasScanned { get; private set; }
    public string Progress { get; set => Set(ref field, value); } = "";
    public string Headline { get; set => Set(ref field, value); } = "垃圾清理";
    public string Note { get; set => Set(ref field, value); } = "";
    public string Action { get; set => Set(ref field, value); } = "清理";
    public bool CanClean { get; set => Set(ref field, value); }

    public IReadOnlyList<JunkGroup> Checked => Items.Where(i => i.IsChecked && i.CanClean).Select(i => i.Data).ToList();

    public static string Format(long bytes) => bytes > 0 ? PathUtil.FormatSize(bytes) : "0 B";

    public Task ScanAsync() => RunAsync(async ct =>
    {
        Note = "";
        Headline = "正在扫描";
        var finished = await LoadAsync(ct);
        var suggested = Items.Where(i => i.Data.Recommended && i.CanClean).Sum(i => i.Data.Size);
        var optional = Items.Where(i => !i.Data.Recommended).Sum(i => i.Data.Size);
        Headline = (suggested > 0 ? $"建议清理 {Format(suggested)}" : "没有建议清理的垃圾") + (optional > 0 ? $"，另有 {Format(optional)} 由你决定" : "");
        if (!finished) Note = "扫描已停止，只列出了一部分。";
    });

    public Task CleanAsync(IReadOnlyList<JunkGroup> groups) => RunAsync(async ct =>
    {
        IsCleaning = true;
        try
        {
            (Headline, Note) = ("正在清理", "");
            Items.Clear();
            var progress = new Progress<string>(s => Progress = s);
            var result = await Task.Run(() => _cleaner.Clean(groups, progress, ct));
            // 停止清理之后仍然要重新扫描，才知道还剩什么
            _stop = new();
            await LoadAsync(_stop.Token);
            Headline = $"已清理 {Format(result.Freed)}";
            Note = string.Join("\n", (result.Skipped > 0 ? [$"跳过 {result.Skipped:N0} 个正在使用、刚有改动或没有权限删除的文件。"] : Array.Empty<string>()).Concat(result.Problems));
        }
        finally { IsCleaning = false; }
    });

    public void Stop()
    {
        Progress = "正在停止…";
        _stop.Cancel();
    }

    public void SelectRecommended()
    {
        foreach (var item in Items) item.IsChecked = item.CanClean && item.Data.Recommended;
    }

    public void SelectNone()
    {
        foreach (var item in Items) item.IsChecked = false;
    }

    private async Task RunAsync(Func<CancellationToken, Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        CanClean = false;
        _stop = new();
        try { await work(_stop.Token); }
        finally { IsBusy = false; Update(); }
    }

    /// <returns>是否扫描完。</returns>
    private async Task<bool> LoadAsync(CancellationToken ct)
    {
        Items.Clear();
        HasScanned = true;
        var progress = new Progress<string>(s => Progress = s);
        IProgress<JunkGroup> found = new Progress<JunkGroup>(Add);
        try { await Task.Run(() => _cleaner.Scan(progress, found.Report, ct)); }
        catch (OperationCanceledException) { return false; }
        return true;
    }

    private void Add(JunkGroup group)
    {
        var item = new JunkItemViewModel(group, group.Blocked.Length == 0 && (_choices.TryGetValue(group.Id, out var choice) ? choice : group.Recommended));
        item.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName != nameof(JunkItemViewModel.IsChecked)) return;
            _choices[group.Id] = item.IsChecked;
            Update();
        };
        // 按分类插入到对应位置
        var index = Items.Count;
        while (index > 0 && Items[index - 1].Order > item.Order) index--;
        Items.Insert(index, item);
    }

    private void Update()
    {
        var groups = Checked;
        CanClean = !IsBusy && groups.Count > 0;
        Action = groups.Sum(g => g.Size) is > 0 and var size ? $"清理 ({Format(size)})" : "清理";
    }
}
