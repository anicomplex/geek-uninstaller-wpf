using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>卸载后查找程序遗留的文件夹、快捷方式、注册表项、服务和计划任务。</summary>
public sealed class LeftoverScanner(SystemLayout layout, SafetyGuard guard)
{
    private static readonly EnumerationOptions TopLevel = new() { IgnoreInaccessible = true };

    private static readonly EnumerationOptions Deep = new()
    {
        RecurseSubdirectories = true, IgnoreInaccessible = true, MaxRecursionDepth = 4,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    /// <param name="app">已卸载（或准备强制删除）的程序，信息是卸载前采集的。</param>
    /// <param name="stillInstalled">仍然安装在本机的其他程序，它们的目录和名称会被排除。</param>
    public List<LeftoverItem> Scan(InstalledApp app, IReadOnlyCollection<InstalledApp> stillInstalled, CancellationToken ct = default)
    {
        var others = stillInstalled.Where(o => o.Id != app.Id).ToList();
        var found = new Dictionary<string, LeftoverItem>();
        void Add(LeftoverItem item)
        {
            if (!found.TryGetValue(item.Identity, out var old) || old.Confidence < item.Confidence) found[item.Identity] = item;
        }

        // 其他仍安装的程序也叫这个名字（例如同一软件的两个版本），名称就不再是可靠依据。
        var strong = NameMatcher.StrongNames(app);
        var otherNames = others.SelectMany(NameMatcher.StrongNames).ToHashSet();
        var otherDirs = others.Select(GetInstallDirectory).OfType<string>().ToList();
        strong.ExceptWith(otherNames);

        var installDir = GetInstallDirectory(app);
        var weak = NameMatcher.WeakNames(app, installDir);
        weak.ExceptWith(otherNames);
        var publisher = NameMatcher.NormalizePublisher(app.Publisher);

        bool SharedWithOthers(string dir) => otherDirs.Any(o => PathUtil.SameOrInside(o, dir) || PathUtil.IsInside(dir, o));

        // 1. 安装目录
        var ownsInstallDir = false;
        if (installDir is not null && guard.CanDeleteFolder(installDir) && !SharedWithOthers(installDir))
        {
            var leaf = NameMatcher.Normalize(Path.GetFileName(installDir));
            var named = strong.Contains(leaf)
                || !IsVendorFolder(leaf, publisher)
                   && (strong.Any(s => leaf.Length >= 4 && (s.StartsWith(leaf, StringComparison.Ordinal) || leaf.StartsWith(s, StringComparison.Ordinal)))
                       // 注册表明确记录、且直接位于 Program Files 等目录下的文件夹，名称不同也可以信任。
                       || weak.Contains(leaf) && PathUtil.Normalize(app.InstallLocation) is not null && IsApplicationRootChild(installDir));
            var personal = layout.OtherProtected.Any(p => PathUtil.IsInside(installDir, p)) || layout.Desktops.Any(d => PathUtil.IsInside(installDir, d));
            ownsInstallDir = named && !personal;
            if (Directory.Exists(installDir))
                Add(Folder(installDir, ownsInstallDir ? Confidence.High : Confidence.Low,
                    ownsInstallDir ? "安装目录" : "安装目录（名称与程序不一致，请确认里面没有其他文件）", app));
        }

        // 2. 常见目录下的同名文件夹
        foreach (var root in layout.ApplicationRoots)
        {
            ct.ThrowIfCancellationRequested();
            foreach (var dir in SafeDirectories(root))
            {
                var name = NameMatcher.Normalize(dir.Name);
                if (name.Length == 0) continue;
                Consider(dir, strong.Contains(name), weak.Contains(name), "同名文件夹");

                var isPublisher = name == publisher || strong.Any(s => s.Length > name.Length && s.StartsWith(name, StringComparison.Ordinal));
                if (!isPublisher || name == "microsoft") continue;
                foreach (var sub in SafeDirectories(dir.FullName))
                {
                    var subName = NameMatcher.Normalize(sub.Name);
                    Consider(sub, subName.Length > 0 && (strong.Contains(subName) || strong.Contains(name + subName)), false, "厂商目录下的同名文件夹");
                }
            }
        }

        void Consider(DirectoryInfo dir, bool isStrong, bool isWeak, string reason)
        {
            if (!isStrong && !isWeak) return;
            if (!guard.CanDeleteFolder(dir.FullName) || SharedWithOthers(dir.FullName)) return;
            Add(Folder(dir.FullName, isStrong ? Confidence.High : Confidence.Low, isStrong ? reason : "名称与安装目录或主程序相同", app));
        }

        // 3. 快捷方式
        ct.ThrowIfCancellationRequested();
        foreach (var item in ScanShortcuts(app, strong, ownsInstallDir ? installDir : null)) Add(item);

        // 4. 注册表
        ct.ThrowIfCancellationRequested();
        foreach (var item in ScanRegistry(app, strong, publisher, ownsInstallDir ? installDir : null)) Add(item);

        // 5. 服务、计划任务、启动项
        if (ownsInstallDir)
        {
            foreach (var entry in PersistenceScanner.Scan(layout))
            {
                if (PathUtil.Normalize(entry.Executable) is { } exe && PathUtil.IsInside(exe, installDir!))
                    Add(entry.ToItem(Confidence.High, $"指向 {exe}", app.Name));
            }
        }

        return RemoveNested(found.Values)
            .OrderByDescending(i => i.Confidence).ThenBy(i => i.Kind).ThenBy(i => i.Path, StringComparer.OrdinalIgnoreCase).ToList();
    }

    /// <summary>安装目录：优先用注册表记录的位置，没有时从卸载程序或图标路径推断。</summary>
    public string? GetInstallDirectory(InstalledApp app)
    {
        if (PathUtil.Normalize(app.InstallLocation) is { } location) return location;
        var candidates = new[] { CommandLine.ParseIcon(app.DisplayIcon)?.Path, CommandLine.Parse(app.UninstallString)?.FileName };
        foreach (var candidate in candidates)
        {
            if (PathUtil.Normalize(candidate) is not { } file || !Path.HasExtension(file)) continue;
            if (Path.GetDirectoryName(file) is not { Length: > 3 } dir) continue;
            if (PathUtil.SameOrInside(dir, layout.Windows)
                || dir.Contains(@"\Package Cache\", StringComparison.OrdinalIgnoreCase)
                || dir.Contains("InstallShield Installation Information", StringComparison.OrdinalIgnoreCase)) continue;
            // 卸载程序经常放在 uninst / bin 子目录里。
            if (Path.GetFileName(dir).ToLowerInvariant() is "uninst" or "uninstall" or "uninstaller" or "bin" or "installer")
                dir = Path.GetDirectoryName(dir)!;
            if (guard.CanDeleteFolder(dir)) return dir;
        }
        return null;
    }

    /// <summary>厂商总目录，下面往往放着同一厂商的多个产品。</summary>
    private static readonly HashSet<string> VendorFolders = new(StringComparer.Ordinal)
    {
        "tencent", "baidu", "netease", "kingsoft", "alibaba", "bytedance", "jetbrains", "360", "qihoo", "sogou", "sohu",
        "thunder", "autodesk", "corel", "logitech", "razer", "lenovo", "huawei", "xiaomi", "dell", "asus", "epic", "ubisoft",
    };

    private static bool IsVendorFolder(string leaf, string publisher) => leaf == publisher || VendorFolders.Contains(leaf);

    private bool IsApplicationRootChild(string dir) =>
        Path.GetDirectoryName(dir) is { } parent && layout.ApplicationRoots.Any(r => PathUtil.Same(r, parent));

    private List<LeftoverItem> ScanShortcuts(InstalledApp app, HashSet<string> strong, string? installDir)
    {
        var items = new List<LeftoverItem>();
        foreach (var menu in layout.StartMenus)
        foreach (var dir in SafeDirectories(Path.Combine(menu, "Programs")))
        {
            if (strong.Contains(NameMatcher.Normalize(dir.Name)) && guard.CanDeleteFolder(dir.FullName))
                items.Add(Folder(dir.FullName, Confidence.High, "开始菜单文件夹", app));
        }
        if (installDir is null) return items;

        items.AddRange(ShellLink.RunSta(() =>
        {
            var links = new List<LeftoverItem>();
            foreach (var file in EnumerateShortcuts(layout))
            {
                if (ShellLink.Read(file) is { } link && PathUtil.Normalize(link.Target) is { } target
                    && PathUtil.IsInside(target, installDir) && guard.CanDeleteFile(file))
                {
                    links.Add(new LeftoverItem { Kind = LeftoverKind.File, Path = file, Confidence = Confidence.High, Reason = $"快捷方式，指向 {target}", AppName = app.Name });
                }
            }
            return links;
        }));
        return items;
    }

    public static IEnumerable<string> EnumerateShortcuts(SystemLayout layout)
    {
        var quickLaunch = Path.Combine(layout.Roaming, @"Microsoft\Internet Explorer\Quick Launch");
        return layout.StartMenus.Append(quickLaunch).Where(Directory.Exists).SelectMany(r => Directory.EnumerateFiles(r, "*.lnk", Deep))
            .Concat(layout.Desktops.Where(Directory.Exists).SelectMany(d => Directory.EnumerateFiles(d, "*.lnk", TopLevel)))
            .Distinct(StringComparer.OrdinalIgnoreCase);
    }

    private List<LeftoverItem> ScanRegistry(InstalledApp app, HashSet<string> strong, string publisher, string? installDir)
    {
        var items = new List<LeftoverItem>();
        void AddKey(RegistryKeyRef key, string reason)
        {
            if (guard.CanDeleteKey(key))
                items.Add(new LeftoverItem { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key, Confidence = Confidence.High, Reason = reason, AppName = app.Name });
        }

        if (app.RegistryKey is { } own && own.Exists()) AddKey(own, "卸载条目");

        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var software in new[] { "SOFTWARE", @"SOFTWARE\WOW6432Node" })
        {
            var root = new RegistryKeyRef(hive, software);
            foreach (var name in SubKeys(root))
            {
                var normalized = NameMatcher.Normalize(name);
                if (normalized.Length == 0) continue;
                var key = new RegistryKeyRef(hive, $@"{software}\{name}");
                if (strong.Contains(normalized)) AddKey(key, "程序设置");

                var isPublisher = normalized == publisher || strong.Any(s => s.Length > normalized.Length && s.StartsWith(normalized, StringComparison.Ordinal));
                if (!isPublisher || normalized == "microsoft") continue;
                foreach (var sub in SubKeys(key))
                {
                    var subName = NameMatcher.Normalize(sub);
                    if (subName.Length > 0 && (strong.Contains(subName) || strong.Contains(normalized + subName)))
                        AddKey(new RegistryKeyRef(hive, $@"{key.Path}\{sub}"), "厂商键下的程序设置");
                }
            }

            if (installDir is null) continue;
            var appPaths = new RegistryKeyRef(hive, $@"{software}\Microsoft\Windows\CurrentVersion\App Paths");
            foreach (var name in SubKeys(appPaths))
            {
                var key = new RegistryKeyRef(hive, $@"{appPaths.Path}\{name}");
                using var opened = key.Open();
                if (PathUtil.Normalize(opened?.GetValue(null) as string) is { } target && PathUtil.IsInside(target, installDir))
                    AddKey(key, "应用程序路径");
            }
        }

        if (installDir is not null) items.AddRange(ScanFirewallRules(app, installDir));
        return items;
    }

    private IEnumerable<LeftoverItem> ScanFirewallRules(InstalledApp app, string installDir)
    {
        var rules = new RegistryKeyRef(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules");
        using var key = rules.Open();
        if (key is null) yield break;
        foreach (var name in key.GetValueNames())
        {
            if (key.GetValue(name) is not string rule) continue;
            var program = rule.Split('|').FirstOrDefault(p => p.StartsWith("App=", StringComparison.OrdinalIgnoreCase));
            if (program is not null && PathUtil.Normalize(program[4..]) is { } target && PathUtil.IsInside(target, installDir) && guard.CanDeleteValue(rules, name))
                yield return new LeftoverItem { Kind = LeftoverKind.RegistryValue, Path = rules.ToString(), Key = rules, ValueName = name, Confidence = Confidence.High, Reason = $"防火墙规则，指向 {target}", AppName = app.Name };
        }
    }

    private static string[] SubKeys(RegistryKeyRef keyRef)
    {
        try
        {
            using var key = keyRef.Open();
            return key?.GetSubKeyNames() ?? [];
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return []; }
    }

    private static IEnumerable<DirectoryInfo> SafeDirectories(string path)
    {
        try { return Directory.Exists(path) ? new DirectoryInfo(path).EnumerateDirectories("*", TopLevel).ToList() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return []; }
    }

    private static LeftoverItem Folder(string path, Confidence confidence, string reason, InstalledApp app) => new()
    {
        Kind = LeftoverKind.Folder, Path = path, Confidence = confidence, Reason = reason, AppName = app.Name,
        SizeBytes = PathUtil.GetDirectorySize(path),
    };

    /// <summary>父文件夹（或父键）已在列表中且置信度不低于子项时，不再单列子项。</summary>
    internal static List<LeftoverItem> RemoveNested(IEnumerable<LeftoverItem> source)
    {
        var items = source.ToList();
        return items.Where(i => !items.Any(p => !ReferenceEquals(p, i) && p.Confidence >= i.Confidence && Contains(p, i))).ToList();

        static bool Contains(LeftoverItem parent, LeftoverItem child) => parent.Kind switch
        {
            LeftoverKind.Folder => child.Kind is LeftoverKind.Folder or LeftoverKind.File && PathUtil.IsInside(child.Path, parent.Path),
            LeftoverKind.RegistryKey => child.Kind is LeftoverKind.RegistryKey && PathUtil.IsInside(child.Path, parent.Path),
            _ => false,
        };
    }
}
