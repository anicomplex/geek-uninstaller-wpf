using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>
/// 某一时刻的系统状态。只记住路径的 64 位散列，几十万个文件也只占十几 MB；
/// 传入上一次快照时，把新出现的内容记在 New 系列属性里。
/// </summary>
public sealed class InstallSnapshot
{
    private readonly HashSet<ulong> _known = [];
    private InstallSnapshot? _baseline;

    public DateTime Time { get; } = DateTime.Now;
    public IReadOnlyList<InstalledApp> Apps { get; private set; } = [];
    public int Count => _known.Count;

    public List<string> NewFolders { get; } = [];
    public List<string> NewFiles { get; } = [];
    public List<string> NewSystemFiles { get; } = [];
    public List<string> NewDrivers { get; } = [];
    public List<RegistryKeyRef> NewKeys { get; } = [];
    public List<AutoStartEntry> NewAutoStarts { get; } = [];
    public List<(string Name, string Target)> NewFirewallRules { get; } = [];

    private InstallSnapshot() { }

    public static InstallSnapshot Take(SystemLayout layout, SafetyGuard guard, Func<IReadOnlyList<InstalledApp>> getApps, IEnumerable<string> drives,
        InstallSnapshot? baseline = null, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        var shot = new InstallSnapshot { _baseline = baseline };
        progress?.Report("正在记录已安装的程序…");
        shot.Apps = getApps();
        shot.ReadRegistry(guard, ct);

        progress?.Report("正在记录服务、计划任务和启动项…");
        foreach (var entry in PersistenceScanner.Scan(layout))
            if (shot.IsNew("auto", $"{entry.Kind}|{entry.DisplayPath}")) shot.NewAutoStarts.Add(entry);
        foreach (var rule in LeftoverScanner.FirewallRules())
            if (shot.IsNew("fw", rule.Name)) shot.NewFirewallRules.Add(rule);
        foreach (var name in Drivers())
            if (shot.IsNew("drv", name)) shot.NewDrivers.Add(name);

        progress?.Report("正在记录程序目录里的文件…");
        // 程序目录逐个文件记录。
        var installRoots = InstallRoots(layout).ToList();
        foreach (var root in installRoots) shot.Walk(root, int.MaxValue, true, guard, ct);
        // 数据目录里各种缓存时刻在变，只看前两层文件夹。
        foreach (var root in DataRoots(layout)) shot.Walk(root, 2, false, guard, ct);
        // 其他盘符下的安装位置，同样只看前两层文件夹。
        foreach (var drive in drives) shot.Walk(drive, 2, false, guard, ct);
        // 有些工具直接在用户目录下建文件夹，例如 .xxx。
        shot.Walk(layout.UserProfile, 1, false, guard, ct);
        foreach (var menu in layout.StartMenus) shot.Walk(Path.Combine(menu, "Programs"), 4, true, guard, ct);
        foreach (var desktop in layout.Desktops) shot.Walk(desktop, 1, true, guard, ct);

        foreach (var folder in new[] { "System32", @"System32\drivers", "SysWOW64" })
        foreach (var file in FileTree.Children(Path.Combine(layout.Windows, folder)).OfType<FileInfo>())
            if (shot.IsNew("sys", file.FullName)) shot.NewSystemFiles.Add(file.FullName);

        shot._baseline = null;
        return shot;
    }

    /// <summary>安装程序放置程序文件的位置。</summary>
    internal static IEnumerable<string> InstallRoots(SystemLayout layout) => new[]
    {
        layout.ProgramFiles, layout.ProgramFilesX86, layout.LocalPrograms,
        Path.Combine(layout.ProgramFiles, "Common Files"), Path.Combine(layout.ProgramFilesX86, "Common Files"),
    }.Distinct(StringComparer.OrdinalIgnoreCase);

    internal static IEnumerable<string> DataRoots(SystemLayout layout) => [layout.ProgramData, layout.Roaming, layout.Local, layout.LocalLow];

    public static IReadOnlyList<string> FixedDrives()
    {
        try { return DriveInfo.GetDrives().Where(d => d.DriveType == DriveType.Fixed && d.IsReady).Select(d => d.Name).ToList(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private bool IsNew(string kind, string path)
    {
        // FNV-1a。万一碰撞，结果只是漏记一项，不会误删。
        var hash = 14695981039346656037UL;
        foreach (var c in kind) hash = (hash ^ c) * 1099511628211UL;
        foreach (var c in path) hash = (hash ^ char.ToLowerInvariant(c)) * 1099511628211UL;
        return _known.Add(hash) && _baseline is not null && !_baseline._known.Contains(hash);
    }

    private void Walk(string root, int depth, bool files, SafetyGuard guard, CancellationToken ct)
    {
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((root, 1));
        while (stack.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            var (current, level) = stack.Pop();
            foreach (var child in FileTree.Children(current))
            {
                if (child is FileInfo)
                {
                    if (files && IsNew("fs", child.FullName)) NewFiles.Add(child.FullName);
                    continue;
                }
                // 受保护的目录（Microsoft、WindowsApps 等）既不能删，也不必记录。
                if (level == 1 && !guard.CanDeleteFolder(child.FullName)) continue;
                if (IsNew("fs", child.FullName))
                {
                    // 整个文件夹都是新的，记文件夹本身就够了；它的内容不再单列。
                    NewFolders.Add(child.FullName);
                    continue;
                }
                if (level < depth && !FileTree.IsLink(child)) stack.Push((child.FullName, level + 1));
            }
        }
    }

    private void ReadRegistry(SafetyGuard guard, CancellationToken ct)
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var software in new[] { "SOFTWARE", @"SOFTWARE\WOW6432Node" })
        foreach (var name in LeftoverScanner.SubKeys(new RegistryKeyRef(hive, software)))
        {
            ct.ThrowIfCancellationRequested();
            var key = new RegistryKeyRef(hive, $@"{software}\{name}");
            var deletable = guard.CanDeleteKey(key);
            if (deletable && IsNew("reg", key.ToString()))
            {
                NewKeys.Add(key);
                continue;
            }
            foreach (var sub in LeftoverScanner.SubKeys(key))
            {
                var child = new RegistryKeyRef(hive, $@"{key.Path}\{sub}");
                if (!guard.CanDeleteKey(child)) break; // 同一个受保护的厂商键下，结论都一样
                if (IsNew("reg", child.ToString())) NewKeys.Add(child);
            }
        }
    }

    private static List<string> Drivers()
    {
        var list = new List<string>();
        using var services = new RegistryKeyRef(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services").Open();
        foreach (var name in services?.GetSubKeyNames() ?? [])
        {
            try
            {
                using var key = services!.OpenSubKey(name);
                if (key?.GetValue("Type") is int type && (type & 0x0F) != 0) list.Add(name);
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
        }
        return list;
    }
}
