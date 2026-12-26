using System.Diagnostics;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>根据文件路径找到它所属的已安装程序。</summary>
public sealed class AppLocator
{
    private readonly List<(InstalledApp App, string Folder)> _folders;

    public AppLocator(IEnumerable<InstalledApp> apps, SystemLayout layout, SafetyGuard guard)
    {
        var scanner = new LeftoverScanner(layout, guard);
        // 目录越深越具体，优先匹配。
        _folders = apps.Select(a => (App: a, Folder: scanner.GetInstallDirectory(a))).Where(x => x.Folder is not null && guard.CanDeleteFolder(x.Folder))
            .Select(x => (x.App, x.Folder!)).OrderByDescending(x => x.Item2.Length).ToList();
    }

    public InstalledApp? Find(string file) => PathUtil.Normalize(file) is { } full ? _folders.FirstOrDefault(x => PathUtil.IsInside(full, x.Folder)).App : null;
}

/// <summary>程序文件自带的说明信息。</summary>
public sealed record FileIdentity(string Description, string Company)
{
    public static FileIdentity Read(string file)
    {
        try
        {
            if (File.Exists(file) && FileVersionInfo.GetVersionInfo(file) is { } info) return new(info.FileDescription?.Trim() ?? "", info.CompanyName?.Trim() ?? "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { }
        return new("", "");
    }
}
