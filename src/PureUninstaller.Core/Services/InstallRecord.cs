using System.Globalization;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>一次安装留下的全部痕迹。</summary>
public sealed record InstallRecord
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public string Publisher { get; init; } = "";
    public string Installer { get; init; } = "";
    public DateTime StartedAt { get; init; }
    public DateTime FinishedAt { get; init; }
    /// <summary>这次安装新增或更新的程序，对应 <see cref="InstalledApp.Id"/>。</summary>
    public IReadOnlyList<string> AppIds { get; init; } = [];
    public IReadOnlyList<string> AppNames { get; init; } = [];
    public IReadOnlyList<LeftoverItem> Items { get; init; } = [];
    /// <summary>只供查看、不会删除的内容，例如写进系统目录的文件和驱动。</summary>
    public IReadOnlyList<string> Notes { get; init; } = [];

    /// <summary>优先按卸载条目匹配；升级后条目可能变化，再按名称匹配。</summary>
    public bool BelongsTo(InstalledApp app) =>
        AppIds.Contains(app.Id, StringComparer.OrdinalIgnoreCase)
        || NameMatcher.Normalize(app.Name) is { Length: > 0 } name && AppNames.Any(n => NameMatcher.Normalize(n) == name);
}

public static class InstallMonitor
{
    private const int MaxUncertain = 200;

    /// <summary>对比前后两次快照，判断哪些新增内容属于刚安装的程序。</summary>
    public static InstallRecord Analyze(InstallSnapshot before, InstallSnapshot after, string installer, SystemLayout layout, SafetyGuard guard)
    {
        var old = before.Apps.ToDictionary(a => a.Id, StringComparer.OrdinalIgnoreCase);
        var added = after.Apps.Where(a => !old.ContainsKey(a.Id)).ToList();
        var updated = after.Apps.Where(a => old.TryGetValue(a.Id, out var o) && (o.Version != a.Version || o.UninstallString != a.UninstallString)).ToList();
        var apps = added.Count > 0 ? added : updated;

        var guess = installer.Length > 0 ? ForcedUninstall.Inspect(installer).Target : null;
        var name = apps.FirstOrDefault()?.Name ?? (NameMatcher.IsUsable(NameMatcher.Normalize(guess?.Name)) ? guess!.Name : Compat.FileStem(installer));
        if (name.IsBlank()) name = $"{after.Time:M 月 d 日} 的安装";
        var publisher = apps.FirstOrDefault()?.Publisher ?? guess?.Publisher ?? "";

        var known = apps.Count > 0 ? apps : [new InstalledApp { Id = "", Name = name, Publisher = publisher }];
        var names = known.SelectMany(NameMatcher.StrongNames).ToHashSet();
        var publishers = known.Select(a => NameMatcher.NormalizePublisher(a.Publisher)).Where(p => p.Length > 0).ToHashSet();
        var scanner = new LeftoverScanner(layout, guard);
        var installDirs = apps.Select(scanner.GetInstallDirectory).OfType<string>().Where(guard.CanDeleteFolder).ToList();

        var items = new List<LeftoverItem>();
        void Add(LeftoverKind kind, string path, bool sure, string reason, RegistryKeyRef? key = null, string? value = null, long size = 0) => items.Add(new LeftoverItem
        {
            Kind = kind, Path = path, Key = key, ValueName = value, SizeBytes = size, AppName = name,
            Confidence = sure ? Confidence.High : Confidence.Low,
            Reason = sure ? reason : reason + "，不能确定属于这个程序",
        });

        bool IsVendor(string normalized) => !names.Contains(normalized) && (publishers.Contains(normalized) || LeftoverScanner.IsVendorFolder(normalized, ""));
        bool IsNamed(string parent, string leaf) => names.Contains(leaf) || leaf.Length > 0 && names.Contains(parent + leaf);

        // ---- 文件夹 ----
        var installRoots = InstallSnapshot.InstallRoots(layout).ToList();
        var dataRoots = InstallSnapshot.DataRoots(layout).ToList();
        var folders = new List<(string Path, string Parent)>();
        foreach (var folder in after.NewFolders.Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var leaf = NameMatcher.Normalize(Compat.FileName(folder));
            // 新出现的厂商总目录要拆开记，否则以后同厂商的其他产品装进来会受牵连。
            if (IsVendor(leaf)) folders.AddRange(FileTree.Directories(folder).Select(d => (d.FullName, leaf)));
            else folders.Add((folder, NameMatcher.Normalize(Compat.FileName(Path.GetDirectoryName(folder) ?? ""))));
        }

        var owned = new List<string>(installDirs);
        foreach (var (path, parent) in folders.Where(f => guard.CanDeleteFolder(f.Path)))
        {
            var named = IsNamed(parent, NameMatcher.Normalize(Compat.FileName(path)));
            var holdsInstall = installDirs.Any(d => PathUtil.SameOrInside(d, path) || PathUtil.IsInside(path, d));
            // Program Files 这类位置平时只有安装程序会新建一级目录。
            var topLevel = installRoots.Any(r => PathUtil.Same(r, Path.GetDirectoryName(path)!)) || LeftoverScanner.IsVendorFolder(parent, "") || publishers.Contains(parent);
            var inInstallRoot = installRoots.Any(r => PathUtil.IsInside(path, r)) && !dataRoots.Any(r => PathUtil.Same(r, Path.GetDirectoryName(path)!));
            var shared = after.Apps.Where(a => !apps.Contains(a)).Select(scanner.GetInstallDirectory).OfType<string>().Any(d => PathUtil.SameOrInside(d, path));
            var sure = !shared && (named || holdsInstall || inInstallRoot && topLevel);
            if (sure) owned.Add(path);
            Add(LeftoverKind.Folder, path, sure, "安装期间新建的文件夹", size: PathUtil.GetDirectorySize(path));
        }
        bool InOwned(string? file) => PathUtil.Normalize(file) is { } f && owned.Any(o => PathUtil.IsInside(f, o));

        // ---- 文件 ----
        var links = after.NewFiles.Where(f => f.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase)).ToList();
        var targets = links.Count == 0 ? [] : ShellLink.RunSta(() => links.ToDictionary(l => l, l => ShellLink.Read(l)?.Target, StringComparer.OrdinalIgnoreCase));
        foreach (var file in after.NewFiles.Where(guard.CanDeleteFile))
        {
            // 安装目录原本就存在（例如覆盖安装）时，新增文件由安装目录统一处理。
            if (owned.Any(o => PathUtil.IsInside(file, o)))
            {
                Add(LeftoverKind.File, file, true, "安装期间写入安装目录");
                continue;
            }
            var isLink = targets.TryGetValue(file, out var target);
            var sure = isLink && InOwned(target);
            Add(LeftoverKind.File, file, sure, isLink ? "安装期间新建的快捷方式" : "安装期间新增的文件");
        }

        // ---- 服务、计划任务、启动项、防火墙 ----
        foreach (var entry in after.NewAutoStarts)
        {
            var sure = InOwned(entry.Executable);
            var item = entry.ToItem(sure ? Confidence.High : Confidence.Low, "安装期间新增" + (sure ? "" : "，不能确定属于这个程序"), name);
            if (item.Kind != LeftoverKind.RegistryValue || guard.CanDeleteValue(item.Key!, item.ValueName)) items.Add(item);
        }
        foreach (var (rule, target) in after.NewFirewallRules.Where(r => guard.CanDeleteValue(LeftoverScanner.FirewallKey, r.Name)))
            items.Add(LeftoverScanner.FirewallItem(rule, target, InOwned(target) ? Confidence.High : Confidence.Low, name));

        // ---- 注册表 ----
        foreach (var key in after.NewKeys)
        {
            var segments = key.Path.Split('\\');
            var leaf = NameMatcher.Normalize(segments[^1]);
            if (IsVendor(leaf))
            {
                foreach (var sub in LeftoverScanner.SubKeys(key))
                    AddKey(new RegistryKeyRef(key.Hive, $@"{key.Path}\{sub}"), leaf);
            }
            else AddKey(key, NameMatcher.Normalize(segments[^2]));
        }
        void AddKey(RegistryKeyRef key, string parent)
        {
            if (guard.CanDeleteKey(key)) Add(LeftoverKind.RegistryKey, key.ToString(), IsNamed(parent, NameMatcher.Normalize(key.Path.Split('\\')[^1])), "安装期间新建的注册表项", key);
        }

        var notes = new List<string>();
        if (added.Count == 0 && updated.Count > 0) notes.Add($"这次安装更新了已有的程序：{string.Join("、", updated.Select(a => a.Name))}");
        notes.AddRange(after.NewDrivers.Select(d => $"安装了驱动 {d}（为避免影响开机，不会删除）"));
        notes.AddRange(after.NewSystemFiles.Take(100).Select(f => $"写入系统目录：{f}（不会删除）"));

        var unique = LeftoverScanner.RemoveNested(items.GroupBy(i => i.Identity).Select(g => g.MaxBy(i => i.Confidence)!));
        var uncertain = unique.Where(i => i.Confidence == Confidence.Low).ToList();
        if (uncertain.Count > MaxUncertain) notes.Add($"另有 {uncertain.Count - MaxUncertain} 项无法确定归属的新增内容没有记录");
        var kept = unique.Where(i => i.Confidence == Confidence.High).Concat(uncertain.Take(MaxUncertain))
            .OrderByDescending(i => i.Confidence).ThenBy(i => i.Kind).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();

        return new InstallRecord
        {
            Id = $"{after.Time:yyyyMMdd-HHmmss-fff}",
            Name = name, Publisher = publisher, Installer = installer,
            StartedAt = before.Time, FinishedAt = after.Time,
            AppIds = apps.Select(a => a.Id).ToList(), AppNames = apps.Select(a => a.Name).ToList(),
            Items = kept, Notes = notes,
        };
    }

    /// <summary>
    /// 记录中目前仍然存在的内容。安装之后情况可能变了：后来又装了别的程序的目录会被剔除，
    /// 与仍安装的程序同名的内容降为“请核对”。
    /// </summary>
    public static List<LeftoverItem> Remaining(InstallRecord record, IReadOnlyCollection<InstalledApp> installed, SystemLayout layout, SafetyGuard guard, InstalledApp? removing = null)
    {
        var others = installed.Where(a => a.Id != removing?.Id && (removing is not null || !record.BelongsTo(a))).ToList();
        var scanner = new LeftoverScanner(layout, guard);
        var otherDirs = others.Select(scanner.GetInstallDirectory).OfType<string>().ToList();
        var otherNames = others.SelectMany(NameMatcher.StrongNames).ToHashSet();

        var result = new List<LeftoverItem>();
        foreach (var item in record.Items)
        {
            if (!StillExists(item, layout, guard)) continue;
            if (item.Kind == LeftoverKind.Folder && LeftoverScanner.IsShared(item.Path, otherDirs)) continue;
            if (item.Kind == LeftoverKind.File && otherDirs.Any(d => PathUtil.IsInside(item.Path, d))) continue;
            var named = item.Kind is LeftoverKind.Folder or LeftoverKind.RegistryKey && otherNames.Contains(NameMatcher.Normalize(Compat.FileName(item.Path)));
            result.Add(named ? item with { Confidence = Confidence.Low, Reason = item.Reason + "，但另一个同名程序仍在" } : item);
        }
        return LeftoverScanner.RemoveNested(result);
    }

    private static bool StillExists(LeftoverItem item, SystemLayout layout, SafetyGuard guard)
    {
        try
        {
            switch (item.Kind)
            {
                case LeftoverKind.Folder: return guard.CanDeleteFolder(item.Path) && Directory.Exists(item.Path);
                case LeftoverKind.File: return guard.CanDeleteFile(item.Path) && File.Exists(item.Path);
                case LeftoverKind.RegistryKey: return item.Key is not null && guard.CanDeleteKey(item.Key) && item.Key.Exists();
                case LeftoverKind.RegistryValue:
                    if (item.Key is null || !guard.CanDeleteValue(item.Key, item.ValueName)) return false;
                    using (var key = item.Key.Open()) return key?.GetValue(item.ValueName) is not null;
                case LeftoverKind.Service: return new RegistryKeyRef(RegistryHive.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{item.Path}").Exists();
                case LeftoverKind.ScheduledTask: return File.Exists(layout.TasksFolder + "\\" + item.Path.TrimStart('\\'));
                default: return false;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or ArgumentException) { return false; }
    }
}

/// <summary>安装记录的存取，每条记录一个 JSON 文件。</summary>
public sealed class InstallRecordStore(string folder)
{
    public static InstallRecordStore Default { get; } = new(AppPaths.MonitorFolder);

    public List<InstallRecord> Load()
    {
        var records = new List<InstallRecord>();
        foreach (var file in FileTree.Children(folder).OfType<FileInfo>().Where(f => f.Extension.Equals(".json", StringComparison.OrdinalIgnoreCase)))
        {
            try { records.Add(Parse(File.ReadAllText(file.FullName), Compat.FileStem(file.Name))); }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { Log.Warn($"安装记录无法读取：{file.Name}：{e.Message}"); }
        }
        return records.OrderByDescending(r => r.FinishedAt).ToList();
    }

    public void Save(InstallRecord record)
    {
        Directory.CreateDirectory(folder);
        File.WriteAllText(FileOf(record), ToJson(record));
    }

    public void Delete(InstallRecord record) => File.Delete(FileOf(record));

    private string FileOf(InstallRecord record) => Path.Combine(folder, Compat.FileName(record.Id) + ".json");

    /// <summary>供卸载流程使用：与该程序有关的所有记录里仍存在的内容。</summary>
    public IEnumerable<LeftoverItem> ItemsFor(InstalledApp app, IReadOnlyCollection<InstalledApp> installed, SystemLayout layout, SafetyGuard guard) =>
        app.Kind == AppKind.Store ? [] : Load().Where(r => r.BelongsTo(app)).SelectMany(r => InstallMonitor.Remaining(r, installed, layout, guard, app)).Select(i => i with { AppName = app.Name });

    internal static string ToJson(InstallRecord r) => JsonText.Write(new (string, object?)[]
    {
        ("name", r.Name), ("publisher", r.Publisher), ("installer", r.Installer),
        ("startedAt", r.StartedAt.ToString("s", CultureInfo.InvariantCulture)), ("finishedAt", r.FinishedAt.ToString("s", CultureInfo.InvariantCulture)),
        ("appIds", r.AppIds), ("appNames", r.AppNames), ("notes", r.Notes),
        ("items", r.Items.Select(i => (object)new (string, object?)[]
        {
            ("kind", i.Kind.ToString()), ("path", i.Path),
            ("hive", i.Key?.HiveShortName ?? ""), ("key", i.Key?.Path ?? ""), ("value", i.ValueName ?? ""),
            ("confidence", i.Confidence.ToString()), ("reason", i.Reason),
            ("size", i.SizeBytes.ToString(CultureInfo.InvariantCulture)),
        }).ToArray()),
    });

    internal static InstallRecord Parse(string text, string id)
    {
        var json = JsonText.Parse(text);
        DateTime Date(string key) => DateTime.TryParse(json.String(key, ""), CultureInfo.InvariantCulture, DateTimeStyles.None, out var d) ? d : default;
        var name = json.String("name");
        return new InstallRecord
        {
            Id = id, Name = name, Publisher = json.String("publisher", ""), Installer = json.String("installer", ""),
            StartedAt = Date("startedAt"), FinishedAt = Date("finishedAt"),
            AppIds = json.Strings("appIds"), AppNames = json.Strings("appNames"), Notes = json.Strings("notes"),
            Items = json.Objects("items").Select(i => new LeftoverItem
            {
                Kind = i.Enum("kind", LeftoverKind.File), Path = i.String("path"),
                Key = i.String("hive", "") switch
                {
                    "HKLM" => new RegistryKeyRef(RegistryHive.LocalMachine, i.String("key", "")),
                    "HKCU" => new RegistryKeyRef(RegistryHive.CurrentUser, i.String("key", "")),
                    _ => null,
                },
                ValueName = i.String("value", "") is { Length: > 0 } v ? v : null,
                Confidence = i.Enum("confidence", Confidence.Low), Reason = i.String("reason", ""), AppName = name,
                SizeBytes = long.TryParse(i.String("size", "0"), out var size) ? size : 0,
            }).ToList(),
        };
    }
}
