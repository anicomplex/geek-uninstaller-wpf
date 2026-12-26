using System.Globalization;
using System.Text;
using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>一个被删除的项目，以及还原它所需的信息。</summary>
public sealed record RemovedItem
{
    public required LeftoverItem Item { get; init; }
    public required RemovalStatus Status { get; init; }
    /// <summary>备份文件名，位于本次操作的备份目录里。</summary>
    public string Backup { get; init; } = "";
    public bool InRecycleBin { get; init; }
    public DateTime BeganUtc { get; init; }
    public DateTime EndedUtc { get; init; }
    public bool Restored { get; init; }
}

/// <summary>一次删除操作，对应一个备份目录。</summary>
public sealed record RecoverySession
{
    public const string ManifestName = "manifest.json";

    public required string Folder { get; init; }
    public DateTime Time { get; init; }
    public IReadOnlyList<RemovedItem> Items { get; init; } = [];
    /// <summary>1.2 及更早版本的备份只有文件，没有清单。</summary>
    public bool IsLegacy { get; init; }

    public string Id => Compat.FileName(Folder);

    public void Save() => File.WriteAllText(Path.Combine(Folder, ManifestName), JsonText.Write(new (string, object?)[]
    {
        ("items", Items.Select(i => (object)LeftoverJson.Write(i.Item).Concat(new (string, object?)[]
        {
            ("app", i.Item.AppName), ("status", i.Status.ToString()), ("backup", i.Backup), ("recycled", i.InRecycleBin),
            ("began", i.BeganUtc.ToString("o", CultureInfo.InvariantCulture)), ("ended", i.EndedUtc.ToString("o", CultureInfo.InvariantCulture)),
            ("restored", i.Restored),
        }).ToArray()).ToArray()),
    }));

    internal static RecoverySession Load(string folder)
    {
        var fallback = DateTime.TryParseExact(Compat.FileName(folder), "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : Directory.GetCreationTime(folder);
        var file = Path.Combine(folder, ManifestName);
        if (!File.Exists(file)) return new RecoverySession { Folder = folder, Time = fallback, IsLegacy = true };

        var json = JsonText.Parse(File.ReadAllText(file));
        static DateTime Utc(string text) => DateTime.TryParse(text, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var d) ? d : default;
        return new RecoverySession
        {
            Folder = folder,
            Time = fallback,
            Items = json.Objects("items").Select(i => new RemovedItem
            {
                Item = LeftoverJson.Read(i, i.String("app", "")), Status = i.Enum("status", RemovalStatus.Deleted),
                Backup = i.String("backup", ""), InRecycleBin = i.Bool("recycled", false),
                BeganUtc = Utc(i.String("began", "")), EndedUtc = Utc(i.String("ended", "")), Restored = i.Bool("restored", false),
            }).ToList(),
        };
    }
}

/// <summary>恢复中心里的一行：一份完整备份连同那次卸载清理掉的残留，或者单独的一条清理记录。</summary>
public sealed record RecoveryEntry(RecoverySession? Session, SavedApp? Saved)
{
    /// <summary>完整备份所属的那次卸载里，净卸另外清理掉的残留。</summary>
    public IReadOnlyList<(RecoverySession Session, RemovedItem Item)> Cleaned { get; init; } = [];
}

public enum RestoreState { Available, Restored, Unavailable }

public sealed record RestoreResult(RemovedItem Item, bool Ok, string Message);

/// <summary>
/// 还原净卸删除过的内容。只还原当初允许删除的位置，并且从不覆盖现有内容：
/// 原位置已经有东西，说明软件重装过，旧数据盖上去只会添乱。
/// </summary>
public sealed class RecoveryCenter(SystemLayout layout, SafetyGuard guard, string root, RecycleBin bin)
{
    public static RecoveryCenter Default { get; } = new(SystemLayout.Current, SafetyGuard.Current, AppPaths.BackupFolder, RecycleBin.Current);

    public List<RecoverySession> Load()
    {
        var sessions = new List<RecoverySession>();
        foreach (var folder in FileTree.Directories(root))
        {
            try { sessions.Add(RecoverySession.Load(folder.FullName)); }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { Log.Warn($"恢复清单无法读取：{folder.Name}：{e.Message}"); }
        }
        return sessions.OrderByDescending(s => s.Time).ToList();
    }

    /// <summary>同一次卸载的完整备份和清理记录合成一行，免得看上去像备份了两份。</summary>
    public static List<RecoveryEntry> Combine(IEnumerable<RecoverySession> sessions, IReadOnlyList<SavedApp> backups)
    {
        SavedApp? Owner(RemovedItem i) => backups.Where(b => b.Name == i.Item.AppName && i.BeganUtc >= Started(b).ToUniversalTime() && i.BeganUtc <= b.Settled.ToUniversalTime())
            .OrderByDescending(Started).FirstOrDefault();
        var alone = new List<RecoveryEntry>();
        var owned = new List<(SavedApp Saved, RecoverySession Session, RemovedItem Item)>();
        foreach (var session in sessions)
        {
            var owners = session.Items.Select(i => (Saved: Owner(i), Item: i)).ToList();
            // 只要有一项不属于任何完整备份，就仍然单独列出，否则那一项会找不到。
            if (owners.Count == 0 || owners.Any(o => o.Saved is null)) alone.Add(new(session, null));
            else owned.AddRange(owners.Select(o => (o.Saved!, session, o.Item)));
        }
        return backups.Select(b => new RecoveryEntry(null, b) { Cleaned = owned.Where(o => ReferenceEquals(o.Saved, b)).Select(o => (o.Session, o.Item)).ToList() })
            .Concat(alone).OrderByDescending(e => e.Saved?.Time ?? e.Session!.Time).ToList();
    }

    /// <summary>备份文件夹以开始备份的时间命名。</summary>
    private static DateTime Started(SavedApp app) =>
        DateTime.TryParseExact(app.Id, "yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture, DateTimeStyles.None, out var t) ? t : app.Time;

    /// <summary>还原完整备份，再把备份里没有、卸载后另外清理掉的残留放回去。</summary>
    public AppRestoreResult RestoreApp(AppBackupStore store, RecoveryEntry entry)
    {
        var result = store.Restore(entry.Saved!);
        if (!result.Ok) return result;
        var lost = new List<string>();
        foreach (var group in entry.Cleaned.GroupBy(c => c.Session))
        {
            var items = group.Select(c => c.Item).ToHashSet();
            var states = Inspect(group.Key).Where(i => items.Contains(i.Item) && i.State != RestoreState.Restored).ToList();
            lost.AddRange(states.Where(i => i.State == RestoreState.Unavailable && !IsPresent(i.Item.Item)).Select(i => $"{i.Item.Item.Path}：{i.Note}"));
            var available = states.Where(i => i.State == RestoreState.Available).Select(i => i.Item).ToList();
            if (available.Count > 0) lost.AddRange(Restore(group.Key, available).Results.Where(r => !r.Ok).Select(r => $"{r.Item.Item.Path}：{r.Message}"));
        }
        return result with { Lost = lost };
    }

    private bool IsPresent(LeftoverItem item)
    {
        switch (item.Kind)
        {
            case LeftoverKind.Folder or LeftoverKind.File or LeftoverKind.ShortcutArguments: return File.Exists(item.Path) || Directory.Exists(item.Path);
            case LeftoverKind.RegistryKey: return item.Key?.Exists() == true;
            case LeftoverKind.RegistryValue: using (var key = item.Key?.Open()) return key?.GetValue(item.ValueName) is not null;
            case LeftoverKind.Service: return LeftoverRemover.IsServiceName(item.Path) && LeftoverRemover.ServiceKey(item.Path).Exists();
            case LeftoverKind.ScheduledTask: return LeftoverRemover.TaskFile(layout, item.Path) is { } task && File.Exists(task);
            default: return false;
        }
    }

    /// <summary>删除一行，连同合并在里面的清理记录。</summary>
    public void Delete(AppBackupStore store, RecoveryEntry entry)
    {
        if (entry.Saved is null) { Delete(entry.Session!); return; }
        store.Delete(entry.Saved);
        Forget(entry);
    }

    /// <summary>删除过期的完整备份和合并在里面的清理记录。单独的清理记录不会自动删除。</summary>
    public int Purge(AppBackupStore store, int days, DateTime now)
    {
        var before = days > 0 ? Combine(Load(), store.Load()).Where(e => e.Cleaned.Count > 0).ToList() : [];
        var count = store.Purge(days, now);
        foreach (var entry in before.Where(e => !Directory.Exists(e.Saved!.Folder)))
        {
            try { Forget(entry); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"过期的清理记录没有删除：{e.Message}"); }
        }
        return count;
    }

    private void Forget(RecoveryEntry entry)
    {
        // 批量卸载时一条记录里有好几个软件，只去掉属于这一个的。重新读取，免得写回旧内容。
        foreach (var id in entry.Cleaned.Select(c => c.Session.Id).Distinct())
        {
            if (Load().FirstOrDefault(s => s.Id == id) is not { } session) continue;
            var mine = entry.Cleaned.Where(c => c.Session.Id == id).Select(c => (c.Item.Item.Identity, c.Item.BeganUtc)).ToHashSet();
            var rest = session.Items.Where(i => !mine.Contains((i.Item.Identity, i.BeganUtc))).ToList();
            if (rest.Count == 0) { Delete(session); continue; }
            (session with { Items = rest }).Save();
            foreach (var file in session.Items.Except(rest).Select(i => BackupFile(session, i)).OfType<string>().Where(File.Exists)) File.Delete(file);
        }
    }

    /// <summary>检查每一项现在能不能还原，不能时给出原因。</summary>
    public List<(RemovedItem Item, RestoreState State, string Note)> Inspect(RecoverySession session, List<RecycledItem>? recycled = null)
    {
        recycled ??= session.Items.Any(i => i.InRecycleBin && !i.Restored) ? bin.Items() : [];
        return session.Items.Select(i =>
        {
            if (i.Restored) return (i, RestoreState.Restored, "已还原");
            var problem = Problem(session, i, recycled);
            return (i, problem is null ? RestoreState.Available : RestoreState.Unavailable, problem ?? "");
        }).ToList();
    }

    private string? Problem(RecoverySession session, RemovedItem removed, List<RecycledItem> recycled)
    {
        var item = removed.Item;
        const string exists = "原位置已有同名内容，不会覆盖";
        const string refused = "位置受保护";
        try
        {
            if (item.Kind is LeftoverKind.Folder or LeftoverKind.File)
            {
                if (!(item.Kind == LeftoverKind.Folder ? guard.CanDeleteFolder(item.Path) : guard.CanDeleteFile(item.Path))) return refused;
                if (File.Exists(item.Path) || Directory.Exists(item.Path)) return removed.Status == RemovalStatus.PendingReboot ? "部分文件被占用，将在重启后永久删除" : exists;
                if (!removed.InRecycleBin) return "当时是永久删除，无法还原";
                return RecycleBin.Find(recycled, item.Path, removed.BeganUtc, removed.EndedUtc) is null ? "回收站里已经没有了" : null;
            }

            if (BackupFile(session, removed) is not { } file || !File.Exists(file)) return "备份文件不见了";
            switch (item.Kind)
            {
                case LeftoverKind.RegistryKey:
                    if (item.Key is null || !guard.CanDeleteKey(item.Key)) return refused;
                    return item.Key.Exists() ? exists : null;
                case LeftoverKind.RegistryValue:
                    if (item.Key is null || !guard.CanDeleteValue(item.Key, item.ValueName)) return refused;
                    using (var key = item.Key.Open()) return key?.GetValue(item.ValueName) is not null ? exists : null;
                case LeftoverKind.Service:
                    if (!LeftoverRemover.IsServiceName(item.Path)) return refused;
                    return LeftoverRemover.ServiceKey(item.Path).Exists() ? "服务仍在。如果刚删除，请重启后再还原" : null;
                case LeftoverKind.ScheduledTask:
                    if (LeftoverRemover.TaskFile(layout, item.Path) is not { } task) return refused;
                    return File.Exists(task) ? exists : null;
                case LeftoverKind.ShortcutArguments:
                    return File.Exists(item.Path) && item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) ? null : "快捷方式已经不在了";
                default: return refused;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return e.Message; }
    }

    private static string? BackupFile(RecoverySession session, RemovedItem item) =>
        item.Backup.Length > 0 && Compat.FileName(item.Backup) == item.Backup ? Path.Combine(session.Folder, item.Backup) : null;

    /// <summary>还原指定的项目，并把结果写回清单。</summary>
    public (RecoverySession Session, List<RestoreResult> Results) Restore(RecoverySession session, IReadOnlyCollection<RemovedItem> items)
    {
        var recycled = bin.Items();
        var results = new List<RestoreResult>();
        // 与删除相反：先放回文件，再登记注册表、服务和任务。
        foreach (var removed in items.OrderBy(i => i.Item.Kind switch { LeftoverKind.Folder => 0, LeftoverKind.File => 1, LeftoverKind.Service => 3, LeftoverKind.ScheduledTask => 4, _ => 2 }))
        {
            RestoreResult result;
            try
            {
                result = Problem(session, removed, recycled) is { } problem
                    ? new(removed, false, problem)
                    : new(removed, true, RestoreOne(session, removed, recycled));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or InvalidOperationException
                                          or ArgumentException or FormatException or System.ComponentModel.Win32Exception)
            {
                result = new(removed, false, e.Message);
            }
            var text = $"{(result.Ok ? "已还原" : "还原失败")}：{removed.Item.Path}{(result.Message.Length > 0 ? $"（{result.Message}）" : "")}";
            if (result.Ok) Log.Info(text);
            else Log.Warn(text);
            results.Add(result);
        }

        var done = results.Where(r => r.Ok).Select(r => r.Item).ToList();
        var updated = session with { Items = session.Items.Select(i => done.Any(d => ReferenceEquals(d, i)) ? i with { Restored = true } : i).ToList() };
        if (done.Count > 0) updated.Save();
        return (updated, results);
    }

    /// <returns>需要告诉用户的补充说明，没有则为空。</returns>
    private string RestoreOne(RecoverySession session, RemovedItem removed, List<RecycledItem> recycled)
    {
        var item = removed.Item;
        var backup = BackupFile(session, removed) ?? "";
        switch (item.Kind)
        {
            case LeftoverKind.Folder or LeftoverKind.File:
                RecycleBin.Restore(RecycleBin.Find(recycled, item.Path, removed.BeganUtc, removed.EndedUtc)!);
                return "";
            case LeftoverKind.RegistryKey or LeftoverKind.RegistryValue:
                ImportReg(backup, item.Key!);
                return "";
            case LeftoverKind.Service:
                ImportReg(backup, LeftoverRemover.ServiceKey(item.Path));
                return "重启后生效";
            case LeftoverKind.ScheduledTask:
                var code = SystemTool.Run("schtasks.exe", "/create", "/tn", item.Path, "/xml", backup);
                if (!File.Exists(LeftoverRemover.TaskFile(layout, item.Path)!)) throw new InvalidOperationException($"schtasks.exe 返回 {code}");
                return "";
            case LeftoverKind.ShortcutArguments:
                File.Copy(backup, item.Path, overwrite: true);
                return "";
            default: throw new InvalidOperationException();
        }
    }

    /// <summary>导入前确认文件只涉及要还原的那个键，避免被改过的备份写到别处。</summary>
    internal static void ImportReg(string file, RegistryKeyRef key)
    {
        var sections = File.ReadLines(file, Encoding.Unicode).Where(l => l.StartsWith('[')).ToList();
        if (sections.Count == 0 || !sections.All(l => l.Equals($"[{key.FullPath}]", StringComparison.OrdinalIgnoreCase) || l.StartsWith($@"[{key.FullPath}\", StringComparison.OrdinalIgnoreCase)))
            throw new FormatException("备份文件的内容与清单不符，没有导入");
        var code = SystemTool.Run("reg.exe", "import", file);
        if (code != 0 || !key.Exists()) throw new InvalidOperationException($"reg.exe 返回 {code}");
    }

    /// <summary>还原过、现在仍在原处、可以重新清理的项目。</summary>
    public static List<LeftoverItem> Restorations(RecoverySession session) => session.Items.Where(i => i.Restored && i.Item.Kind != LeftoverKind.ShortcutArguments).Select(i => i.Item).ToList();

    /// <summary>撤销还原：把还原回来的内容重新清理掉，会生成一条新的记录。</summary>
    /// <returns>没有清理的原因，全部成功时为空。</returns>
    public List<string> Undo(RecoverySession session, IEnumerable<InstalledApp> installed, LeftoverRemover remover)
    {
        var scanner = new LeftoverScanner(layout, guard);
        var folders = installed.Select(scanner.GetInstallDirectory).OfType<string>().ToList();
        var problems = new List<string>();
        var items = Restorations(session);
        // 还原之后又装了软件，这些位置可能已经是新装的内容。
        foreach (var item in items.Where(i => i.Kind is LeftoverKind.Folder or LeftoverKind.File && folders.Any(f => PathUtil.SameOrInside(f, i.Path) || PathUtil.IsInside(i.Path, f))).ToList())
        {
            problems.Add($"{item.Path}：里面装着软件，没有动");
            items.Remove(item);
        }
        var results = remover.Remove(items);
        problems.AddRange(results.Where(r => !r.Ok).Select(r => $"{r.Item.Path}：{(r.Message.Length > 0 ? r.Message : "位置受保护")}"));
        var done = results.Where(r => r.Ok).Select(r => r.Item).ToHashSet();
        var rest = session.Items.Where(i => !done.Contains(i.Item)).ToList();
        if (rest.Count == 0) Delete(session);
        else (session with { Items = rest }).Save();
        return problems;
    }

    /// <summary>删除一条清理记录。回收站里的文件不受影响。</summary>
    public void Delete(RecoverySession session)
    {
        if (!PathUtil.Same(Path.GetDirectoryName(session.Folder)!, root)) throw new InvalidOperationException("不是备份目录");
        Directory.Delete(session.Folder, true);
    }
}
