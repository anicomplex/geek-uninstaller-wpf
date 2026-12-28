using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public sealed record JunkFile(string Path, long Size, long Written);

/// <summary>一类垃圾和扫描到的具体文件。清理时只删这里列出的文件。</summary>
public sealed class JunkGroup
{
    public required string Id { get; init; }
    public required string Section { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    /// <summary>删掉后没有影响，默认勾选。</summary>
    public bool Recommended { get; init; }
    /// <summary>具体位置和各自的大小。</summary>
    public IReadOnlyList<string> Contents { get; init; } = [];
    public IReadOnlyList<JunkFile> Files { get; init; } = [];
    public IReadOnlyList<string> EmptyFolders { get; init; } = [];
    public long Size { get; init; }
    /// <summary>个数；由 Windows 组件清理的不知道个数，为 0。</summary>
    public long Count { get; init; }
    public string Unit { get; init; } = "个文件";
    /// <summary>现在不能清理的原因，为空表示可以清理。</summary>
    public string Blocked { get; init; } = "";

    internal Func<string>? Check { get; init; }
    /// <summary>不是逐个删文件的项目：执行清理，返回释放的字节数，失败时为 -1。</summary>
    internal Func<CancellationToken, Action<int>, long>? Run { get; init; }
}

public sealed record JunkResult(long Freed, long Deleted, long Skipped, IReadOnlyList<string> Problems);

/// <summary>系统垃圾清理。只处理 <see cref="JunkRules"/> 写明的位置，不按扩展名全盘查找。</summary>
public sealed class JunkCleaner(SystemLayout layout)
{
    /// <summary>分类，按显示顺序。</summary>
    public static IReadOnlyList<string> Sections => JunkRules.Sections;

    internal Func<IReadOnlyList<RunningProcess>> Processes { get; init; } = ProcessService.GetProcesses;
    internal Func<IReadOnlyList<string>> PendingFiles { get; init; } = ReadPendingFiles;
    internal Func<bool> UpdatePending { get; init; } = IsUpdatePending;
    internal Func<(long Bytes, long Count)> RecycleBin { get; init; } = VerifiedDelete.RecycleBin;
    internal Func<bool> EmptyRecycleBin { get; init; } = VerifiedDelete.EmptyRecycleBin;
    internal Action ClearRecent { get; init; } = VerifiedDelete.ClearRecentDocuments;
    internal Func<string, CancellationToken, long> Measure { get; init; } = VolumeCaches.Measure;
    internal Func<string, CancellationToken, Action<int>, long> Purge { get; init; } = VolumeCaches.Purge;
    internal RegistryKeyRef Explorer { get; init; } = new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer");
    /// <summary>运行 net.exe，返回退出码。</summary>
    internal Func<string, string, int> Net { get; init; } = (verb, service) => SystemTool.Run("net.exe", verb, service);
    /// <summary>小于这个大小的缓存不值得列出来。</summary>
    internal long Negligible { get; init; } = 100 * 1024;

    /// <summary>只读。没有内容的分类不返回；每完成一类就通过 <paramref name="found"/> 交给界面。</summary>
    public List<JunkGroup> Scan(IProgress<string>? progress = null, Action<JunkGroup>? found = null, CancellationToken ct = default)
    {
        var groups = new List<JunkGroup>();
        void Add(JunkGroup group) { groups.Add(group); found?.Invoke(group); }

        var running = Processes();
        var busy = running.Select(p => p.Path).Concat(PendingFiles()).Append(Compat.ProcessPath).ToList();
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        progress?.Report("正在查找软件缓存…");
        foreach (var rule in new JunkRules(layout, IsRunning, UpdatePending).All())
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"正在扫描{rule.Title}…");
            if (rule.Id == "shortcuts")
            {
                if (BrokenShortcuts() is { Count: > 0 } links)
                    Add(Group(rule, links.Select(l => l.File).ToList(), [], links.Select(l => $"{l.File.Path} → {l.Target}"), "个快捷方式"));
                continue;
            }
            var (files, folders, contents) = (new List<JunkFile>(), new List<string>(), new List<string>());
            foreach (var root in rule.Roots.Select(r => r with { Path = PathUtil.Normalize(r.Path) ?? "" }).Where(r => r.Path.Length > 0 && VerifiedDelete.IsRealFolder(r.Path) && seen.Add(r.Path + "|" + r.Deep)))
            {
                var start = files.Count;
                Collect(root, busy, files, folders, ct);
                var own = files.Skip(start).ToList();
                if (own.Count == 0) continue;
                contents.Add($"{root.Path}（{Format(own.Sum(f => f.Size))}）");
                // 临时文件夹里什么都有，列出最大的几项
                if (root.ByItem && rule.Roots.Count == 1)
                    contents.AddRange(own.GroupBy(f => f.Path.Substring(root.Path.Length + 1).Split('\\')[0], f => f.Size).Select(g => (g.Key, Size: g.Sum())).OrderByDescending(g => g.Size).Take(8).Select(g => $"    {g.Key}（{Format(g.Size)}）"));
            }
            if (files.Count > 0 && files.Sum(f => f.Size) >= Negligible) Add(Group(rule, files, folders, contents, "个文件"));
        }

        progress?.Report("正在查看回收站…");
        if (RecycleBin() is { Count: > 0 } bin)
            Add(new JunkGroup
            {
                Id = "bin", Section = JunkRules.System, Title = "回收站", Detail = "清空所有磁盘的回收站。通过净卸删除、还留在回收站里的残留文件，清空后也不能再从恢复中心还原。",
                Size = bin.Bytes, Count = bin.Count, Run = (_, _) => EmptyRecycleBin() ? bin.Bytes : -1,
            });
        foreach (var trace in Traces()) Add(trace);

        var rules = new JunkRules(layout, IsRunning, UpdatePending);
        foreach (var (key, title, detail, recommended, isUpdate) in JunkRules.Handlers)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"正在扫描{title}…");
            var size = Measure(key, ct);
            if (size < Math.Max(1, Negligible)) continue;
            Func<string>? check = isUpdate ? rules.CheckUpdate : null;
            Add(new JunkGroup
            {
                Id = "windows-" + key, Section = JunkRules.System, Title = title, Detail = detail, Recommended = recommended, Size = size,
                Check = check, Blocked = check?.Invoke() ?? "", Run = (token, percent) =>
                {
                    // 组件不会报告实际删了多少，正在使用的也会留下，所以清理后再量一次
                    var before = Purge(key, token, percent);
                    return before < 0 || token.IsCancellationRequested ? -1 : Math.Max(0, before - Measure(key, token));
                },
            });
        }
        return groups;
    }

    private static string Format(long bytes) => bytes > 0 ? PathUtil.FormatSize(bytes) : "0 B";

    private bool IsRunning(string name) => Processes().Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    private static JunkGroup Group(JunkRule rule, IReadOnlyList<JunkFile> files, IReadOnlyList<string> folders, IEnumerable<string> contents, string unit) => new()
    {
        Id = rule.Id, Section = rule.Section, Title = rule.Title, Detail = rule.Detail, Recommended = rule.Recommended, Check = rule.Check, Blocked = rule.Check?.Invoke() ?? "",
        Files = files, EmptyFolders = folders, Contents = contents.ToList(), Size = files.Sum(f => f.Size), Count = files.Count, Unit = unit,
    };

    private static void Collect(JunkRoot root, List<string> busy, List<JunkFile> files, List<string> folders, CancellationToken ct)
    {
        var limit = DateTime.UtcNow - root.Age;
        // 解压出来的文件修改时间可能很早，所以创建时间也要看。
        bool Old(FileSystemInfo i) => root.Age == default || (i.LastWriteTimeUtc < limit && i.CreationTimeUtc < limit);
        void Add(IEnumerable<FileSystemInfo> items)
        {
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (item is FileInfo file) files.Add(ToJunk(file));
                else if (root.RemoveFolders) folders.Add(item.FullName);
            }
        }
        if (root.ByItem)
        {
            foreach (var item in FileTree.Children(root.Path))
            {
                ct.ThrowIfCancellationRequested();
                if (FileTree.IsLink(item) || !Old(item) || busy.Any(p => PathUtil.SameOrInside(p, item.FullName))) continue;
                var content = item is DirectoryInfo ? FileTree.Walk(item.FullName, includeLinks: true).ToList() : [];
                // 里面有链接的，指向哪里说不准，整个保留。
                if (content.All(c => Old(c) && !FileTree.IsLink(c))) Add(content.Prepend(item));
            }
            return;
        }
        Add(FileTree.Walk(root.Path, maxDepth: root.Deep ? int.MaxValue : 0).Where(i => i is DirectoryInfo || ((root.Name?.Invoke(i.Name) ?? true) && Old(i))));
    }

    private static JunkFile ToJunk(FileInfo file) => new(file.FullName, file.Length, file.LastWriteTimeUtc.ToFileTimeUtc());

    // ---- 快捷方式和使用痕迹 ----

    private List<(JunkFile File, string Target)> BrokenShortcuts() => ShellLink.RunSta(() =>
    {
        var result = new List<(JunkFile, string)>();
        foreach (var file in layout.StartMenus.Concat(layout.Desktops).Select(p => PathUtil.Normalize(p) ?? "").Where(VerifiedDelete.IsRealFolder).SelectMany(p => FileTree.Walk(p)).OfType<FileInfo>())
        {
            if (!file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) || ShellLink.Read(file.FullName) is not { } link) continue;
            if (PathUtil.Normalize(link.Target) is not { } target || File.Exists(target) || Directory.Exists(target)) continue;
            // 移动硬盘没插、网络断开时目标也会找不到；系统目录里的由 Windows 管理。
            if (PathUtil.IsInside(target, layout.Windows) || !IsFixedDrive(target)) continue;
            result.Add((ToJunk(file), target));
        }
        return result;
    });

    private static bool IsFixedDrive(string path)
    {
        try { return new DriveInfo(path.Substring(0, 2)) is { DriveType: DriveType.Fixed, IsReady: true }; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return false; }
    }

    private IEnumerable<JunkGroup> Traces()
    {
        var recent = FileTree.Children(Path.Combine(layout.Roaming, @"Microsoft\Windows\Recent")).OfType<FileInfo>().Where(f => f.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase)).ToList();
        if (recent.Count > 0)
            yield return new JunkGroup
            {
                Id = "recent", Section = JunkRules.Traces, Title = "最近打开的文件记录", Detail = "开始菜单、任务栏右键菜单和资源管理器里显示的最近使用记录。只清记录，不删除文件本身。",
                Size = recent.Sum(f => f.Length), Count = recent.Count, Unit = "条记录", Run = (_, _) => { ClearRecent(); return 0; },
            };
        var keys = new[] { "RunMRU", "TypedPaths" }.Select(n => Explorer with { Path = Explorer.Path + "\\" + n }).ToList();
        var count = keys.Sum(k => { using var key = k.Open(); return key?.GetValueNames().Count(n => n.Length > 0 && n != "MRUList") ?? 0; });
        if (count > 0)
            yield return new JunkGroup
            {
                Id = "typed", Section = JunkRules.Traces, Title = "运行和地址栏输入记录", Detail = "在“运行”对话框和资源管理器地址栏里输入过的内容。", Count = count, Unit = "条记录",
                Run = (_, _) =>
                {
                    foreach (var k in keys)
                    {
                        using var key = k.Open(writable: true);
                        foreach (var name in key?.GetValueNames() ?? []) key!.DeleteValue(name, false);
                    }
                    return 0;
                },
            };
    }

    // ---- 清理 ----

    /// <summary>直接删除，不进回收站。中途停止时返回已经完成的部分。</summary>
    public JunkResult Clean(IReadOnlyList<JunkGroup> groups, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        long freed = 0, deleted = 0, skipped = 0;
        var problems = new List<string>();
        foreach (var group in groups)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report($"正在清理{group.Title}…");
            // 确认期间软件可能又打开了，更新也可能开始安装
            if (group.Check?.Invoke() is { Length: > 0 } blocked) { problems.Add($"{group.Title}：{blocked}"); continue; }
            if (group.Run is { } run)
            {
                var bytes = run(ct, percent => progress?.Report($"正在清理{group.Title}… {percent}%"));
                if (bytes < 0) problems.Add($"{group.Title}：没有清理完");
                else (freed, deleted) = (freed + bytes, deleted + group.Count);
                continue;
            }
            // 2 = 服务本来就没有运行
            var stop = group.Id == "update" ? Net("stop", "wuauserv") : 2;
            try
            {
                if (stop is not (0 or 2)) { problems.Add($"{group.Title}：Windows 更新服务停不下来，没有清理"); continue; }
                foreach (var file in group.Files)
                {
                    if (ct.IsCancellationRequested) break;
                    if (VerifiedDelete.File(file.Path, file.Size, file.Written)) (freed, deleted) = (freed + file.Size, deleted + 1);
                    else if (File.Exists(file.Path)) skipped++;
                }
                // 先删最里层
                foreach (var folder in group.EmptyFolders.OrderByDescending(f => f.Length)) VerifiedDelete.EmptyFolder(folder);
            }
            finally { if (stop != 2) Net("start", "wuauserv"); }
        }
        if (ct.IsCancellationRequested) problems.Add("已停止，后面的没有清理");
        Log.Info($"垃圾清理：{string.Join("、", groups.Select(g => g.Title))}；释放 {Format(freed)}，删除 {deleted} 个，跳过 {skipped} 个" + string.Concat(problems.Select(p => "；" + p)));
        return new(freed, deleted, skipped, problems);
    }

    /// <summary>登记在重启时移动或删除的文件，安装程序还要用。</summary>
    private static List<string> ReadPendingFiles()
    {
        using var session = new RegistryKeyRef(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager").Open();
        return (session?.GetValue("PendingFileRenameOperations") as string[] ?? [])
            .Select(s => PathUtil.Normalize(s.TrimStart('!').Replace(@"\??\", ""))).OfType<string>().ToList();
    }

    private static bool IsUpdatePending() => new[] { @"Component Based Servicing\RebootPending", @"WindowsUpdate\Auto Update\RebootRequired" }
        .Any(k => new RegistryKeyRef(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\" + k).Exists()) || IsInstallingUpdate();

    /// <summary>
    /// 问 Windows 更新是否正在安装。不能看 TiWorker.exe 是否在运行：统计旧更新的大小就会启动它，几分钟后才退出。
    /// </summary>
    internal static bool IsInstallingUpdate()
    {
        try
        {
            if (Type.GetTypeFromProgID("Microsoft.Update.Installer") is not { } type) return false;
            var installer = Activator.CreateInstance(type)!;
            try { return type.InvokeMember("IsBusy", System.Reflection.BindingFlags.GetProperty, null, installer, null) is true; }
            finally { System.Runtime.InteropServices.Marshal.FinalReleaseComObject(installer); }
        }
        catch (Exception e) when (e is System.Runtime.InteropServices.COMException or System.Reflection.TargetInvocationException or InvalidCastException or UnauthorizedAccessException)
        {
            Log.Warn("无法查询 Windows 更新的状态：" + (e.InnerException ?? e).Message);
            return false;
        }
    }
}
