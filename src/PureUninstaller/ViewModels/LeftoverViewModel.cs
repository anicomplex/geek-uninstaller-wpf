using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using PureUninstaller.Infrastructure;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.ViewModels;

public sealed class LeftoverItemViewModel(LeftoverItem item) : ObservableObject
{
    public LeftoverItem Item { get; } = item;

    public bool IsChecked { get; set => Set(ref field, value); } = item.Confidence == Confidence.High;
    public string Result { get; set => Set(ref field, value); } = "";

    public string Kind => KindName(Item.Kind);
    public string Path => Item.ValueName is null ? Item.Path : $"{Item.Path} → {Item.ValueName}";
    public string Reason => Item.Reason;
    public string SizeText => PathUtil.FormatSize(Item.SizeBytes);
    public string AppName => Item.AppName;
    public bool NeedsReview => Item.Confidence == Confidence.Low;

    public static string KindName(LeftoverKind kind) => kind switch
    {
        LeftoverKind.Folder => "文件夹",
        LeftoverKind.File => "文件",
        LeftoverKind.RegistryKey => "注册表项",
        LeftoverKind.RegistryValue => "注册表值",
        LeftoverKind.Service => "服务",
        LeftoverKind.ScheduledTask => "计划任务",
        LeftoverKind.ShortcutArguments => "快捷方式",
        _ => "",
    };
}

public sealed class LeftoverViewModel : ObservableObject
{
    public LeftoverViewModel(IEnumerable<LeftoverItem> items)
    {
        Items = new(items.Select(i => new LeftoverItemViewModel(i)));
        foreach (var item in Items) item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(LeftoverItemViewModel.IsChecked)) Update(); };
        View = CollectionViewSource.GetDefaultView(Items);
        if (Items.Select(i => i.AppName).Distinct().Count() > 1)
            View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(LeftoverItemViewModel.AppName)));
        Update();
    }

    public ObservableCollection<LeftoverItemViewModel> Items { get; }
    public ICollectionView View { get; }

    public bool IsBusy { get; set => Set(ref field, value); }
    public int CheckedCount { get; set => Set(ref field, value); }
    public string Summary { get; set => Set(ref field, value); } = "";
    public bool? AllChecked { get; set => Set(ref field, value); }

    public void ToggleAll(bool value)
    {
        foreach (var item in Items) item.IsChecked = value;
    }

    /// <summary>删除勾选项；成功的从列表移除，失败的留下并显示原因。</summary>
    public async Task<(int Removed, int Failed, string? Backup)> RemoveCheckedAsync()
    {
        IsBusy = true;
        try
        {
            var targets = Items.Where(i => i.IsChecked).ToList();
            var remover = new LeftoverRemover(SystemLayout.Current, SafetyGuard.Current) { UseRecycleBin = App.Settings.UseRecycleBin };
            var results = await Task.Run(() => remover.Remove(targets.Select(t => t.Item)));
            var failed = 0;
            foreach (var result in results)
            {
                var item = targets.First(t => ReferenceEquals(t.Item, result.Item));
                if (result.Ok) Items.Remove(item);
                else
                {
                    failed++;
                    item.Result = result.Status == RemovalStatus.Refused ? "受保护，未删除" : $"删除失败：{result.Message}";
                }
            }
            return (results.Count - failed, failed, remover.BackupFolder);
        }
        finally
        {
            IsBusy = false;
            Update();
        }
    }

    private void Update()
    {
        var selected = Items.Where(i => i.IsChecked).ToList();
        CheckedCount = selected.Count;
        AllChecked = selected.Count == 0 ? false : selected.Count == Items.Count ? true : null;
        var size = PathUtil.FormatSize(selected.Sum(i => i.Item.SizeBytes));
        Summary = $"共 {Items.Count} 项，已选 {selected.Count} 项" + (size.Length > 0 ? $"，{size}" : "");
    }
}
