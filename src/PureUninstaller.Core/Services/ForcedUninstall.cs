using System.Diagnostics;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>从用户给出的文件推断出的程序信息，供界面预填。</summary>
public sealed record ForcedTarget(string Name, string Publisher, string Folder);

/// <summary>强制卸载没有出现在程序列表里的软件：由用户指定名称或安装文件夹。</summary>
public static class ForcedUninstall
{
    private static readonly HashSet<string> SubFolders = new(StringComparer.OrdinalIgnoreCase)
    {
        "bin", "x64", "x86", "win32", "win64", "uninst", "uninstall", "uninstaller", "installer", "program", "current",
    };

    /// <summary>识别程序文件、快捷方式或文件夹。无法识别时返回原因。</summary>
    public static (ForcedTarget? Target, string Error) Inspect(string path)
    {
        if (path.Trim().Trim('"').EndsWith(".lnk", StringComparison.OrdinalIgnoreCase))
        {
            if (ShellLink.RunSta(() => ShellLink.Read(path.Trim().Trim('"')))?.Target is not { Length: > 0 } target) return (null, "这个快捷方式没有指向文件。");
            path = target;
        }
        if (PathUtil.Normalize(path) is not { } full) return (null, "这不是有效的本地路径。");
        if (Directory.Exists(full)) return (Describe(full, MainProgram(full)), "");
        if (!File.Exists(full)) return (null, "文件不存在。");

        var folder = Path.GetDirectoryName(full)!;
        // 主程序常放在 bin、x64 或 app-1.2.3 之类的子目录里，向上找到真正的安装目录。
        while (folder.Length > 3 && (SubFolders.Contains(Compat.FileName(folder)) || Compat.FileName(folder).StartsWith("app-", StringComparison.OrdinalIgnoreCase)))
            folder = Path.GetDirectoryName(folder)!;
        return (Describe(folder, full), "");
    }

    private static ForcedTarget Describe(string folder, string? program)
    {
        string name = "", publisher = "";
        if (program is not null)
        {
            try
            {
                var info = FileVersionInfo.GetVersionInfo(program);
                name = First(info.ProductName, info.FileDescription);
                publisher = First(info.CompanyName);
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        }
        if (!NameMatcher.IsUsable(NameMatcher.Normalize(name))) name = Compat.FileName(folder);
        return new ForcedTarget(name, publisher, folder);

        static string First(params string?[] values) => values.Select(v => v?.Trim()).FirstOrDefault(v => !v.IsBlank()) ?? "";
    }

    private static string? MainProgram(string folder) =>
        FileTree.Children(folder).OfType<FileInfo>()
            .Where(f => f.Extension.Equals(".exe", StringComparison.OrdinalIgnoreCase) && !f.Name.StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            .OrderByDescending(f => NameMatcher.Normalize(Compat.FileStem(f.Name)) == NameMatcher.Normalize(Compat.FileName(folder)))
            .ThenByDescending(f => f.Length).FirstOrDefault()?.FullName;

    /// <summary>
    /// 检查输入并得到要强制卸载的程序。能对上已安装的程序时直接用它的登记信息，这样卸载条目也会一并清除。
    /// </summary>
    public static (InstalledApp? App, bool Matched, string Error) Resolve(string? name, string? publisher, string? folder,
        IReadOnlyCollection<InstalledApp> installed, SystemLayout layout, SafetyGuard guard)
    {
        name = name?.Trim() ?? "";
        if (folder.IsBlank())
        {
            var normalized = NameMatcher.Normalize(name);
            if (normalized.Length == 0) return (null, false, "请填写程序名称，或选择它的安装文件夹。");
            var same = installed.Where(a => NameMatcher.Normalize(a.Name) == normalized).ToList();
            if (same.Count == 1) return (same[0], true, "");
            if (same.Count > 1) return (null, false, $"有 {same.Count} 个已安装的程序都叫这个名字，请到“桌面程序”里右键选择具体的一个。");
            if (!NameMatcher.IsUsable(normalized)) return (null, false, "这个名称太短或太常见，只凭它查找容易误删。请同时选择安装文件夹。");
            return (new InstalledApp { Id = "forced:" + normalized, Name = name, Publisher = publisher ?? "" }, false, "");
        }

        if (PathUtil.Normalize(folder) is not { } full) return (null, false, "安装文件夹不是有效的本地路径。");
        if (!Directory.Exists(full)) return (null, false, "安装文件夹不存在。如果文件已经删掉了，可以只填程序名称来清理残留。");
        if (!guard.CanDeleteFolder(full)) return (null, false, "这个文件夹是系统目录、个人目录，或多个程序共用的目录，不能整个删除。请选择程序自己的文件夹。");

        var scanner = new LeftoverScanner(layout, guard);
        var located = installed.Select(a => (App: a, Dir: scanner.GetInstallDirectory(a))).Where(x => x.Dir is not null).ToList();
        if (located.Where(x => PathUtil.Same(x.Dir!, full)).Select(x => x.App).ToList() is { Count: > 0 } exact)
        {
            if (exact.Count > 1) return (null, false, $"有 {exact.Count} 个已安装的程序共用这个文件夹：{Names(exact)}。请先正常卸载它们。");
            exact[0].LocationConfirmed = true;
            return (exact[0], true, "");
        }
        if (located.Where(x => PathUtil.IsInside(x.Dir!, full)).Select(x => x.App).ToList() is { Count: > 0 } inner)
            return (null, false, $"这个文件夹里还装着 {Names(inner)}，会被一起删掉。请选择更具体的文件夹。");
        if (located.FirstOrDefault(x => PathUtil.IsInside(full, x.Dir!)).App is { } outer)
            return (null, false, $"这个文件夹属于已安装的“{outer.Name}”，请到“桌面程序”里对它强制卸载。");

        return (new InstalledApp
        {
            Id = "forced:" + full.ToLowerInvariant(),
            Name = name.Length > 0 ? name : Compat.FileName(full),
            Publisher = publisher ?? "",
            InstallLocation = full,
            LocationConfirmed = true,
        }, false, "");
    }

    private static string Names(IReadOnlyCollection<InstalledApp> apps) =>
        string.Join("、", apps.Take(3).Select(a => $"“{a.Name}”")) + (apps.Count > 3 ? $"等 {apps.Count} 个程序" : "");
}
