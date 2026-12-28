using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public sealed record JunkFile(string Path, long Size, long Written);

/// <summary>一类垃圾和扫描到的具体文件。清理时只删这里列出的文件。</summary>
public sealed class JunkGroup
{
    public required string Id { get; init; }
    public required string Title { get; init; }
    public required string Detail { get; init; }
    /// <summary>删掉后没有影响，默认勾选。</summary>
    public bool Recommended { get; init; }
    public IReadOnlyList<string> Folders { get; init; } = [];
    public IReadOnlyList<JunkFile> Files { get; init; } = [];
    public IReadOnlyList<string> EmptyFolders { get; init; } = [];
    public long Size { get; init; }
    public long Count { get; init; }
    /// <summary>现在不能清理的原因，为空表示可以清理。</summary>
    public string Blocked { get; init; } = "";
}

public sealed record JunkResult(long Freed, long Deleted, long Skipped, IReadOnlyList<string> Problems);

/// <summary>系统垃圾清理。只处理下面写明的位置，不按扩展名全盘查找，也不碰聊天软件的数据。</summary>
public sealed class JunkCleaner(SystemLayout layout)
{
    /// <summary>与 Windows 磁盘清理一致：临时文件 7 天没有改动才算垃圾。</summary>
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    /// <param name="ByItem">把根目录下的每一项当作整体，里面有任何较新的内容或正在运行的程序就整个保留。</param>
    private sealed record Root(string Path, Func<string, bool>? Name = null, bool Deep = true, TimeSpan Age = default, bool ByItem = false, bool RemoveFolders = false);

    private sealed record Rule(string Id, string Title, string Detail, bool Recommended, IReadOnlyList<Root> Roots, string? Process = null, bool IsUpdate = false);

    internal Func<IReadOnlyList<RunningProcess>> Processes { get; init; } = ProcessService.GetProcesses;
    internal Func<IReadOnlyList<string>> PendingFiles { get; init; } = ReadPendingFiles;
    internal Func<bool> UpdatePending { get; init; } = IsUpdatePending;
    internal Func<(long Bytes, long Count)> RecycleBin { get; init; } = VerifiedDelete.RecycleBin;
    internal Func<bool> EmptyRecycleBin { get; init; } = VerifiedDelete.EmptyRecycleBin;
    /// <summary>运行 net.exe，返回退出码。</summary>
    internal Func<string, string, int> Net { get; init; } = (verb, service) => SystemTool.Run("net.exe", verb, service);

    private IEnumerable<Rule> Rules()
    {
        string W(string p) => Path.Combine(layout.Windows, p);
        string L(string p) => Path.Combine(layout.Local, p);
        string Low(string p) => Path.Combine(layout.LocalLow, p);
        static bool Dump(string name) => name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
        Root Temp(string path) => new(path, Age: Week, ByItem: true, RemoveFolders: true);
        string[] reports = ["ReportArchive", "ReportQueue", "Temp"];

        yield return new("temp-user", "用户临时文件", "软件和安装包留下的临时文件，只清理 7 天内没有改动过的。", true, [Temp(L("Temp"))]);
        yield return new("temp-windows", "Windows 临时文件", "系统和服务留下的临时文件，只清理 7 天内没有改动过的。", true, [Temp(W("Temp"))]);
        yield return new("reports", "错误报告", "程序出错时 Windows 生成的报告。", true,
            reports.SelectMany(r => new[] { Path.Combine(layout.ProgramData, @"Microsoft\Windows\WER", r), L($@"Microsoft\Windows\WER\{r}") }).Select(p => new Root(p, RemoveFolders: true)).ToList());
        yield return new("logs", "Windows 更新旧日志", "已经归档的组件日志，7 天以前的。", true,
            [new(W(@"Logs\CBS"), n => n.StartsWith("CbsPersist_", StringComparison.OrdinalIgnoreCase), Deep: false, Age: Week)]);

        foreach (var (name, folder, process) in new[]
        {
            ("Chrome", @"Google\Chrome\User Data", "chrome.exe"), ("Edge", @"Microsoft\Edge\User Data", "msedge.exe"), ("Brave", @"BraveSoftware\Brave-Browser\User Data", "brave.exe"),
            ("Vivaldi", @"Vivaldi\User Data", "vivaldi.exe"), ("QQ 浏览器", @"Tencent\QQBrowser\User Data", "QQBrowser.exe"), ("360 极速浏览器", @"360Chrome\Chrome\User Data", "360chrome.exe"),
        })
        {
            // 有 Preferences 的才是用户配置目录
            var profiles = FileTree.Directories(L(folder)).Where(d => !FileTree.IsLink(d) && File.Exists(Path.Combine(d.FullName, "Preferences")));
            yield return Browser(name, process, profiles.SelectMany(d => new[] { "Cache", "Code Cache", "GPUCache" }.Select(c => Path.Combine(d.FullName, c))));
        }
        yield return Browser("Firefox", "firefox.exe", FileTree.Directories(L(@"Mozilla\Firefox\Profiles")).Where(d => !FileTree.IsLink(d)).Select(d => Path.Combine(d.FullName, "cache2")));

        yield return new("shader", "显卡着色器缓存", "删除后会自动重建，但游戏第一次启动会变慢或短暂卡顿。", false,
            new[] { L("D3DSCache"), L(@"NVIDIA\DXCache"), L(@"NVIDIA\GLCache"), Low(@"NVIDIA\PerDriverVersion\DXCache"), L(@"AMD\DxCache"), L(@"AMD\DxcCache"), L(@"AMD\GLCache"), Low(@"Intel\ShaderCache") }.Select(p => new Root(p)).ToList());
        yield return new("dumps", "崩溃和蓝屏转储", "排查蓝屏、程序崩溃时要用，没有这类问题可以清理。", false,
            [new(L("CrashDumps"), Dump), new(W("Minidump"), Dump), new(W("LiveKernelReports"), Dump), new(layout.Windows, n => n.Equals("MEMORY.DMP", StringComparison.OrdinalIgnoreCase), Deep: false)]);
        yield return new("update", "Windows 更新下载文件", "更新安装后留下的下载文件。还没装完的更新需要重新下载。清理时会暂停 Windows 更新服务。", false,
            [new(W(@"SoftwareDistribution\Download"), RemoveFolders: true)], IsUpdate: true);

        static Rule Browser(string name, string process, IEnumerable<string> folders) =>
            new("browser-" + process, name + " 缓存", "网页图片、脚本等缓存。不影响登录状态、密码、历史记录和书签，之后第一次打开网页会慢一点。", true, folders.Select(f => new Root(f)).ToList(), process);
    }

    /// <summary>只读。没有内容的分类不返回。</summary>
    public List<JunkGroup> Scan(IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var running = Processes();
        var busy = running.Select(p => p.Path).Concat(PendingFiles()).Append(Compat.ProcessPath).ToList();
        var groups = new List<JunkGroup>();
        foreach (var rule in Rules())
        {
            progress?.Report($"正在扫描{rule.Title}…");
            var (files, folders) = (new List<JunkFile>(), new List<string>());
            var roots = rule.Roots.Select(r => r with { Path = PathUtil.Normalize(r.Path) ?? "" }).Where(r => r.Path.Length > 0 && VerifiedDelete.IsRealFolder(r.Path)).ToList();
            foreach (var root in roots) Collect(root, busy, files, folders, ct);
            if (files.Count == 0) continue;
            groups.Add(new JunkGroup
            {
                Id = rule.Id, Title = rule.Title, Detail = rule.Detail, Recommended = rule.Recommended, Blocked = Blocker(rule, running),
                Folders = roots.Select(r => r.Path).Where(p => files.Any(f => PathUtil.IsInside(f.Path, p))).ToList(),
                Files = files, EmptyFolders = folders, Size = files.Sum(f => f.Size), Count = files.Count,
            });
        }
        progress?.Report("正在查看回收站…");
        if (RecycleBin() is { Count: > 0 } bin)
            groups.Add(new JunkGroup { Id = "bin", Title = "回收站", Detail = "清空所有磁盘的回收站。通过净卸删除、还留在回收站里的残留文件，清空后也不能再从恢复中心还原。", Size = bin.Bytes, Count = bin.Count });
        return groups;
    }

    private string Blocker(Rule rule, IReadOnlyList<RunningProcess> running)
    {
        bool Runs(string name) => running.Any(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
        if (rule.Process is { } process && Runs(process)) return "浏览器正在运行（可能在后台），完全退出后重新扫描";
        if (rule.IsUpdate && (Runs("TiWorker.exe") || UpdatePending())) return "有更新正在安装或等待重启，完成后再清理";
        return "";
    }

    private static void Collect(Root root, List<string> busy, List<JunkFile> files, List<string> folders, CancellationToken ct)
    {
        var limit = DateTime.UtcNow - root.Age;
        // 解压出来的文件修改时间可能很早，所以创建时间也要看。
        bool Old(FileSystemInfo i) => root.Age == default || (i.LastWriteTimeUtc < limit && i.CreationTimeUtc < limit);
        void Add(IEnumerable<FileSystemInfo> items)
        {
            foreach (var item in items)
            {
                ct.ThrowIfCancellationRequested();
                if (item is FileInfo file) files.Add(new(file.FullName, file.Length, file.LastWriteTimeUtc.ToFileTimeUtc()));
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

    /// <summary>直接删除，不进回收站。</summary>
    public JunkResult Clean(IReadOnlyList<JunkGroup> groups, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        long freed = 0, deleted = 0, skipped = 0;
        var problems = new List<string>();
        var rules = Rules().ToDictionary(r => r.Id);
        foreach (var group in groups)
        {
            if (ct.IsCancellationRequested) break;
            progress?.Report($"正在清理{group.Title}…");
            if (group.Id == "bin")
            {
                if (EmptyRecycleBin()) (freed, deleted) = (freed + group.Size, deleted + group.Count);
                else problems.Add("回收站没有清空");
                continue;
            }
            // 确认期间浏览器可能又打开了，更新也可能开始安装
            var rule = rules[group.Id];
            if (Blocker(rule, Processes()) is { Length: > 0 } blocked) { problems.Add($"{group.Title}：{blocked}"); continue; }
            // 2 = 服务本来就没有运行
            var stop = rule.IsUpdate ? Net("stop", "wuauserv") : 2;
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
        Log.Info($"垃圾清理：{string.Join("、", groups.Select(g => g.Title))}；释放 {(freed > 0 ? PathUtil.FormatSize(freed) : "0 B")}，删除 {deleted} 个，跳过 {skipped} 个" + string.Concat(problems.Select(p => "；" + p)));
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
        .Any(k => new RegistryKeyRef(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\" + k).Exists());
}
