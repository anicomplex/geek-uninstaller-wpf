using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Data;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

/// <summary>桌面程序页和商店应用页共用的列表。</summary>
public sealed class AppListViewModel : ObservableObject
{
    private readonly Func<List<InstalledApp>> _load;
    private CancellationTokenSource _background = new();
    private bool _bulk;

    public AppListViewModel(AppKind kind, Func<List<InstalledApp>> load)
    {
        Kind = kind;
        _load = load;
        View = CollectionViewSource.GetDefaultView(Items);
        View.Filter = o => Matches((AppItemViewModel)o);
        SortBy(nameof(AppItemViewModel.Name), false);
    }

    public AppKind Kind { get; }
    public ObservableCollection<AppItemViewModel> Items { get; } = [];
    public ICollectionView View { get; }
    public bool Loaded { get; private set; }

    public string Search
    {
        get;
        set
        {
            if (!Set(ref field, value)) return;
            View.Refresh();
            UpdateSummary();
        }
    } = "";
    public bool IsLoading { get; set => Set(ref field, value); }
    public string Error { get; set => Set(ref field, value); } = "";
    public string Summary { get; set => Set(ref field, value); } = "";
    public int CheckedCount
    {
        get;
        private set { if (Set(ref field, value)) OnPropertyChanged(nameof(BatchText)); }
    }
    public bool? AllChecked { get; set => Set(ref field, value); } = false;
    public string EmptyText { get; set => Set(ref field, value); } = "";

    public string BatchText => CheckedCount > 0 ? $"批量卸载 ({CheckedCount})" : "批量卸载";

    public string SortProperty { get; private set; } = nameof(AppItemViewModel.Name);
    public bool SortDescending { get; private set; }

    public IReadOnlyList<InstalledApp> CheckedApps => Items.Where(i => i.IsChecked).Select(i => i.App).ToList();
    public IReadOnlyList<InstalledApp> VisibleApps => View.Cast<AppItemViewModel>().Select(i => i.App).ToList();

    public async Task LoadAsync()
    {
        _background.Cancel();
        _background = new CancellationTokenSource();
        var ct = _background.Token;
        var keep = Items.Where(i => i.IsChecked).Select(i => i.App.Id).ToHashSet();

        IsLoading = true;
        Error = "";
        try
        {
            var apps = await Task.Run(() =>
            {
                var list = _load();
                var usage = new UsageReader(SystemLayout.Current, SafetyGuard.Current).Read(list);
                foreach (var app in list) app.Usage = usage.TryGetValue(app.Id, out var found) ? found : null;
                return list;
            });
            if (ct.IsCancellationRequested) return;
            foreach (var old in Items) old.PropertyChanged -= OnItemChanged;
            Items.Clear();
            foreach (var app in apps)
            {
                var item = new AppItemViewModel(app) { IsChecked = keep.Contains(app.Id) };
                item.PropertyChanged += OnItemChanged;
                Items.Add(item);
            }
            Loaded = true;
        }
        catch (Exception e)
        {
            Log.Error("读取程序列表失败", e);
            Error = Kind == AppKind.Store ? $"无法读取商店应用：{e.Message}" : $"无法读取程序列表：{e.Message}";
        }
        finally { IsLoading = false; }
        UpdateSummary();
        _ = LoadDetailsAsync(Items.ToList(), ct);
    }

    /// <summary>图标和缺失的大小在后台补齐，不阻塞列表显示。</summary>
    private async Task LoadDetailsAsync(List<AppItemViewModel> items, CancellationToken ct)
    {
        try
        {
            foreach (var item in items)
            {
                if (ct.IsCancellationRequested) return;
                item.Icon = await Task.Run(() => IconLoader.Load(item.App), ct);
            }
            var guard = SafetyGuard.Current;
            foreach (var item in items.Where(i => i.SizeBytes == 0 && i.App.InstallLocation is not null))
            {
                var dir = item.App.InstallLocation!;
                // 安装目录登记成 C:\ 或 Program Files 的程序不统计，否则会算出整盘大小。
                if (Kind == AppKind.Desktop && !guard.CanDeleteFolder(dir)) continue;
                var size = await Task.Run(() => PathUtil.GetDirectorySize(dir, ct), ct);
                if (size > 0) item.UpdateSize(size);
            }
            UpdateSummary();
        }
        catch (OperationCanceledException) { }
    }

    public void SortBy(string property, bool? descending = null)
    {
        SortDescending = descending ?? (SortProperty == property ? !SortDescending : property is nameof(AppItemViewModel.SizeBytes) or nameof(AppItemViewModel.InstallDate) or nameof(AppItemViewModel.LastUsed));
        SortProperty = property;
        View.SortDescriptions.Clear();
        View.SortDescriptions.Add(new SortDescription(property, SortDescending ? ListSortDirection.Descending : ListSortDirection.Ascending));
        if (property != nameof(AppItemViewModel.Name)) View.SortDescriptions.Add(new SortDescription(nameof(AppItemViewModel.Name), ListSortDirection.Ascending));
    }

    private bool Matches(AppItemViewModel item) =>
        Search.Trim() is not { Length: > 0 } q
        || q.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
            item.Name.Contains(w, StringComparison.CurrentCultureIgnoreCase) || item.Publisher.Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>表头复选框：只作用于当前搜索结果。</summary>
    public void ToggleVisible(bool value)
    {
        _bulk = true;
        foreach (AppItemViewModel item in View) item.IsChecked = value;
        _bulk = false;
        UpdateSummary();
    }

    public void ClearChecks()
    {
        _bulk = true;
        foreach (var item in Items) item.IsChecked = false;
        _bulk = false;
        UpdateSummary();
    }

    private void OnItemChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AppItemViewModel.IsChecked) && !_bulk) UpdateSummary();
    }

    private void UpdateSummary()
    {
        var visible = View.Cast<AppItemViewModel>().ToList();
        var selected = Items.Where(i => i.IsChecked).ToList();
        CheckedCount = selected.Count;
        var visibleChecked = visible.Count(i => i.IsChecked);
        AllChecked = visibleChecked == 0 ? false : visibleChecked == visible.Count ? true : null;

        var total = PathUtil.FormatSize(visible.Sum(i => i.SizeBytes));
        var text = $"共 {visible.Count} 个程序" + (total.Length > 0 ? $"，{total}" : "");
        if (selected.Count > 0)
        {
            var size = PathUtil.FormatSize(selected.Sum(i => i.SizeBytes));
            text = $"已选 {selected.Count} 个" + (size.Length > 0 ? $"，{size}" : "");
        }
        Summary = text;
        EmptyText = visible.Count > 0 || IsLoading || Error.Length > 0 ? ""
            : Search.Trim().Length > 0 ? $"没有找到与“{Search.Trim()}”匹配的程序" : "没有可显示的程序";
    }
}
