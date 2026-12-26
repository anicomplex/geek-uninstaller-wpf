using System.Collections.ObjectModel;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

/// <summary>恢复中心里的一行：一份完整备份，或一条清理记录。</summary>
public sealed class SessionViewModel(RecoveryEntry entry, int available)
{
    public RecoveryEntry Entry { get; } = entry;
    public RecoverySession? Session => Entry.Session;
    public SavedApp? Saved => Entry.Saved;
    public string Folder => Saved?.Folder ?? Session!.Folder;
    public DateTime When => Saved?.Time ?? Session!.Time;
    public bool IsFull => Saved is not null;
    public bool IsRecord => Saved is null;
    public string DeleteText => IsFull ? "删除备份" : "删除记录";
    public bool CanRestoreApp => Saved is { Restored: false };
    public bool CanUndo => Session is not null && RecoveryCenter.Restorations(Session).Count > 0;
    public string Title
    {
        get
        {
            if (Saved is not null) return Saved.AppVersion.Length > 0 && !Saved.Name.Contains(Saved.AppVersion) ? $"{Saved.Name} {Saved.AppVersion}" : Saved.Name;
            var names = Session!.Items.Select(i => i.Item.AppName).Where(n => n.Length > 0).Distinct().ToList();
            return names.Count == 0 ? Session.IsLegacy ? "旧版本的记录" : "未命名的操作" : string.Join("、", names.Take(3)) + (names.Count > 3 ? $" 等 {names.Count} 个程序" : "");
        }
    }
    public string Time => When.ToString("yyyy-MM-dd HH:mm");
    public string Summary
    {
        get
        {
            if (Saved is not null)
                return Saved.Restored ? "已还原" : $"{Saved.FileCount} 个文件，{PathUtil.FormatSize(Saved.SizeBytes)}，注册表 {Saved.KeyCount} 项"
                    + (Saved.Partial ? "，软件只卸载或还原了一部分" : "") + (Saved.Missing.Count > 0 ? $"，有 {Saved.Missing.Count} 处变化没有备份到" : "") + Expiry;
            if (Session!.IsLegacy) return "没有清单，不能在这里还原。打开文件夹，双击里面的 .reg 文件可以恢复注册表。";
            var restored = Session.Items.Count(i => i.Restored);
            return $"清理了 {Session.Items.Count} 项残留" + (restored > 0 ? $"，已还原 {restored} 项" : "") + (available > 0 ? $"，可还原 {available} 项" : "，没有可还原的内容");
        }
    }
    private string Expiry => App.Settings.BackupDays == 0 ? "" : $"，{Saved!.Time.AddDays(App.Settings.BackupDays):M 月 d 日}后自动删除";
    public bool CanView => Session is { IsLegacy: false };
}

public sealed class RecoveryViewModel : ObservableObject
{
    public ObservableCollection<SessionViewModel> Sessions { get; } = [];
    public string EmptyText { get; private set => Set(ref field, value); } = "正在读取…";
    public bool IsBusy { get; private set => Set(ref field, value); }
    public string BusyText { get; private set => Set(ref field, value); } = "";

    /// <returns>已有操作在进行时不执行，返回默认值。</returns>
    public async Task<T?> RunAsync<T>(string text, Func<T> work)
    {
        if (IsBusy) return default;
        (BusyText, IsBusy) = (text, true);
        try { return await Task.Run(work); }
        finally { IsBusy = false; }
    }

    public async Task LoadAsync()
    {
        var sessions = await Task.Run(() =>
        {
            var recycled = RecycleBin.Current.Items();
            return RecoveryCenter.Combine(RecoveryCenter.Default.Load(), AppBackupStore.Default.Load())
                .Select(e => new SessionViewModel(e, e.Session is { } s ? RecoveryCenter.Default.Inspect(s, recycled).Count(i => i.State == RestoreState.Available) : 0)).ToList();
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
    public string SizeText => IsEmptyFolder ? "空文件夹" : PathUtil.FormatSize(Removed.Item.SizeBytes);
    /// <summary>清理之前程序文件已经被它自带的卸载程序删掉了。</summary>
    private bool IsEmptyFolder => Removed.Item is { Kind: LeftoverKind.Folder, SizeBytes: 0 };
    public string Note => note.Length > 0 ? note : IsEmptyFolder ? "里面的文件已由软件自带的卸载程序删除，还原后不能使用" : Removed.InRecycleBin ? "在回收站里" : Removed.Item.Kind == LeftoverKind.Service ? "有备份，还原后需要重启" : "有备份";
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
