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
    public string Size => JunkViewModel.Format(Data.Size);
    public string Count => $"{Data.Count:N0} 个文件";
    public string Folders => string.Join("\n", Data.Folders);
    public string Group => Data.Recommended ? "建议清理" : "由你决定（默认不勾选）";
}

public sealed class JunkViewModel : ObservableObject
{
    private readonly JunkCleaner _cleaner = new(SystemLayout.Current);
    /// <summary>用户改过的勾选，重新扫描后保留。</summary>
    private readonly Dictionary<string, bool> _choices = [];

    public JunkViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(JunkItemViewModel.Group)));
    }

    public ObservableCollection<JunkItemViewModel> Items { get; } = [];
    public ICollectionView View { get; }
    public bool IsBusy { get; set => Set(ref field, value); }
    public bool HasScanned { get; private set; }
    public string Progress { get; set => Set(ref field, value); } = "";
    public string Headline { get; set => Set(ref field, value); } = "垃圾清理";
    public string Note { get; set => Set(ref field, value); } = "";
    public string Action { get; set => Set(ref field, value); } = "清理";
    public bool CanClean { get; set => Set(ref field, value); }

    public IReadOnlyList<JunkGroup> Checked => Items.Where(i => i.IsChecked && i.CanClean).Select(i => i.Data).ToList();

    public static string Format(long bytes) => bytes > 0 ? PathUtil.FormatSize(bytes) : "0 B";

    public Task ScanAsync() => RunAsync(async () =>
    {
        Note = "";
        await LoadAsync();
        var suggested = Items.Where(i => i.Data.Recommended && i.CanClean).Sum(i => i.Data.Size);
        var optional = Items.Where(i => !i.Data.Recommended).Sum(i => i.Data.Size);
        Headline = (suggested > 0 ? $"建议清理 {Format(suggested)}" : "没有建议清理的垃圾") + (optional > 0 ? $"，另有 {Format(optional)} 由你决定" : "");
    });

    public Task CleanAsync(IReadOnlyList<JunkGroup> groups) => RunAsync(async () =>
    {
        Items.Clear();
        var progress = new Progress<string>(s => Progress = s);
        var result = await Task.Run(() => _cleaner.Clean(groups, progress));
        await LoadAsync();
        Headline = $"已清理 {Format(result.Freed)}";
        Note = string.Join("\n", (result.Skipped > 0 ? [$"跳过 {result.Skipped:N0} 个正在使用、刚有改动或没有权限删除的文件。"] : Array.Empty<string>()).Concat(result.Problems));
    });

    private async Task RunAsync(Func<Task> work)
    {
        if (IsBusy) return;
        IsBusy = true;
        CanClean = false;
        try { await work(); }
        finally { IsBusy = false; Update(); }
    }

    private async Task LoadAsync()
    {
        Items.Clear();
        var progress = new Progress<string>(s => Progress = s);
        var groups = await Task.Run(() => _cleaner.Scan(progress));
        foreach (var group in groups)
        {
            var item = new JunkItemViewModel(group, group.Blocked.Length == 0 && (_choices.TryGetValue(group.Id, out var choice) ? choice : group.Recommended));
            item.PropertyChanged += (_, e) =>
            {
                if (e.PropertyName != nameof(JunkItemViewModel.IsChecked)) return;
                _choices[group.Id] = item.IsChecked;
                Update();
            };
            Items.Add(item);
        }
        HasScanned = true;
    }

    private void Update()
    {
        CanClean = !IsBusy && Checked.Count > 0;
        Action = Checked.Count > 0 ? $"清理 ({Format(Checked.Sum(g => g.Size))})" : "清理";
    }
}
