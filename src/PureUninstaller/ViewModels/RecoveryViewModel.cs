using System.Collections.ObjectModel;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

public sealed class SessionViewModel(RecoverySession session, int available)
{
    public RecoverySession Session { get; } = session;
    public string Title
    {
        get
        {
            var names = Session.Items.Select(i => i.Item.AppName).Where(n => n.Length > 0).Distinct().ToList();
            return names.Count == 0 ? Session.IsLegacy ? "旧版本的备份" : "未命名的操作" : string.Join("、", names.Take(3)) + (names.Count > 3 ? $" 等 {names.Count} 个程序" : "");
        }
    }
    public string Time => Session.Time.ToString("yyyy-MM-dd HH:mm");
    public string Summary
    {
        get
        {
            if (Session.IsLegacy) return "没有清单，不能在这里还原。打开文件夹，双击里面的 .reg 文件可以恢复注册表。";
            var restored = Session.Items.Count(i => i.Restored);
            return $"删除了 {Session.Items.Count} 项" + (restored > 0 ? $"，已还原 {restored} 项" : "") + (available > 0 ? $"，可还原 {available} 项" : "，没有可还原的内容");
        }
    }
    public bool CanView => !Session.IsLegacy;
}

public sealed class RecoveryViewModel : ObservableObject
{
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];
    public string EmptyText { get; private set => Set(ref field, value); } = "正在读取…";

    public async Task LoadAsync()
    {
        var sessions = await Task.Run(() =>
        {
            var recycled = RecycleBin.Current.Items();
            return RecoveryCenter.Default.Load().Select(s => new SessionViewModel(s, RecoveryCenter.Default.Inspect(s, recycled).Count(i => i.State == RestoreState.Available))).ToList();
        });
        Sessions.Clear();
        sessions.ForEach(Sessions.Add);
        EmptyText = Sessions.Count == 0 ? "还没有删除过内容" : "";
    }
}

public sealed class RestoreItemViewModel(RemovedItem removed, RestoreState state, string note) : ObservableObject
{
    public RemovedItem Removed { get; } = removed;
    public bool IsAvailable { get; } = state == RestoreState.Available;
    public bool IsChecked { get; set => Set(ref field, value); } = state == RestoreState.Available;
    public string Kind => LeftoverItemViewModel.KindName(Removed.Item.Kind);
    public string Path => Removed.Item.ValueName is null ? Removed.Item.Path : $"{Removed.Item.Path} → {Removed.Item.ValueName}";
    public string SizeText => PathUtil.FormatSize(Removed.Item.SizeBytes);
    public string Note => note.Length > 0 ? note : Removed.InRecycleBin ? "在回收站里" : Removed.Item.Kind == LeftoverKind.Service ? "有备份，还原后需要重启" : "有备份";
}

public sealed class RestoreViewModel : ObservableObject
{
    private RecoverySession _session;

    public RestoreViewModel(RecoverySession session) => _session = session;

    public ObservableCollection<RestoreItemViewModel> Items { get; } = [];
    public int CheckedCount { get; private set => Set(ref field, value); }
    public bool IsBusy { get; private set => Set(ref field, value); }
    public string Status { get; private set => Set(ref field, value); } = "";

    public async Task LoadAsync()
    {
        var items = await Task.Run(() => RecoveryCenter.Default.Inspect(_session));
        Items.Clear();
        foreach (var (item, state, note) in items)
        {
            var vm = new RestoreItemViewModel(item, state, note);
            vm.PropertyChanged += (_, _) => Update();
            Items.Add(vm);
        }
        Update();
    }

    private void Update() => CheckedCount = Items.Count(i => i.IsChecked);

    /// <returns>没有成功的项目说明，全部成功时为空。</returns>
    public async Task<string> RestoreAsync()
    {
        IsBusy = true;
        try
        {
            var targets = Items.Where(i => i.IsChecked).Select(i => i.Removed).ToList();
            var (session, results) = await Task.Run(() => RecoveryCenter.Default.Restore(_session, targets));
            _session = session;
            await LoadAsync();
            var ok = results.Count(r => r.Ok);
            Status = $"已还原 {ok} 项" + (results.Any(r => r.Ok && r.Item.Item.Kind == LeftoverKind.Service) ? "，服务在重启后生效" : "");
            return string.Join("\n", results.Where(r => !r.Ok).Select(r => $"{r.Item.Item.Path}：{r.Message}"));
        }
        finally { IsBusy = false; }
    }
}
