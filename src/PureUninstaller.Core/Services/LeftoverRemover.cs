using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>删除残留。文件默认进回收站，注册表、服务和任务先备份再删除，备份失败则不删。</summary>
public sealed class LeftoverRemover(SystemLayout layout, SafetyGuard guard)
{
    private string? _backupFolder;
    private int _backupIndex;
    private string _currentBackup = "";
    private bool _currentRecycled;
    private readonly List<RemovedItem> _removed = [];

    public bool UseRecycleBin { get; init; } = true;
    public string BackupRoot { get; init; } = AppPaths.BackupFolder;
    /// <summary>本次操作的备份目录，含恢复清单；什么都没删时为 null。</summary>
    public string? BackupFolder => _backupFolder;

    public List<RemovalResult> Remove(IEnumerable<LeftoverItem> items, IProgress<string>? progress = null)
    {
        var results = new List<RemovalResult>();
        // 先停服务和任务，再删注册表，最后删文件，减少文件被占用的情况。
        foreach (var item in items.OrderBy(Order))
        {
            RemovalResult result;
            var began = DateTime.UtcNow;
            (_currentBackup, _currentRecycled) = ("", false);
            try { result = RemoveOne(item); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException
                                          or System.ComponentModel.Win32Exception or InvalidOperationException or ArgumentException
                                          or System.Runtime.InteropServices.COMException)
            {
                result = new RemovalResult(item, RemovalStatus.Failed, e.Message);
            }
            var text = $"{Describe(result.Status)}：{item.Path}{(item.ValueName is null ? "" : $" → {item.ValueName}")}{(result.Message.Length > 0 ? $"（{result.Message}）" : "")}";
            // 有监听者时由它负责写日志，避免同一行记录两次。
            if (progress is not null) progress.Report(text);
            else if (result.Ok) Log.Info(text);
            else Log.Warn(text);
            results.Add(result);
            if (result.Status is RemovalStatus.Deleted or RemovalStatus.PendingReboot)
                _removed.Add(new RemovedItem { Item = item, Status = result.Status, Backup = _currentBackup, InRecycleBin = _currentRecycled, BeganUtc = began, EndedUtc = DateTime.UtcNow });
        }
        SaveManifest();
        return results;
    }

    private void SaveManifest()
    {
        if (_removed.Count == 0) return;
        try { new RecoverySession { Folder = EnsureBackupFolder(), Time = DateTime.Now, Items = _removed }.Save(); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"恢复清单没有写入：{e.Message}"); }
    }

    private static int Order(LeftoverItem item) => item.Kind switch
    {
        LeftoverKind.Service => 0,
        LeftoverKind.ScheduledTask => 1,
        LeftoverKind.RegistryValue => 2,
        LeftoverKind.RegistryKey => 3,
        LeftoverKind.ShortcutArguments => 4,
        LeftoverKind.File => 5,
        _ => 6,
    };

    private static string Describe(RemovalStatus status) => status switch
    {
        RemovalStatus.Deleted => "已删除",
        RemovalStatus.PendingReboot => "重启后删除",
        RemovalStatus.AlreadyGone => "已不存在",
        RemovalStatus.Refused => "已拒绝（受保护）",
        _ => "删除失败",
    };

    private RemovalResult RemoveOne(LeftoverItem item) => item.Kind switch
    {
        LeftoverKind.Folder => RemoveFolder(item),
        LeftoverKind.File => RemoveFile(item),
        LeftoverKind.RegistryKey => RemoveKey(item),
        LeftoverKind.RegistryValue => RemoveValue(item),
        LeftoverKind.Service => RemoveService(item),
        LeftoverKind.ScheduledTask => RemoveTask(item),
        LeftoverKind.ShortcutArguments => FixShortcut(item),
        _ => throw new InvalidOperationException(),
    };

    // ---- 文件 ----

    private RemovalResult RemoveFolder(LeftoverItem item)
    {
        if (!guard.CanDeleteFolder(item.Path)) return new(item, RemovalStatus.Refused);
        var dir = new DirectoryInfo(PathUtil.Normalize(item.Path)!);
        if (!dir.Exists) return new(item, RemovalStatus.AlreadyGone);

        // 目录联接只删链接本身，绝不进入目标。
        if (FileTree.IsLink(dir))
        {
            dir.Delete(false);
            return new(item, RemovalStatus.Deleted, "目录联接，目标未动");
        }

        if (UseRecycleBin) _currentRecycled = NativeMethods.MoveToRecycleBin(dir.FullName);
        else TryDeleteTree(dir);

        dir.Refresh();
        if (!dir.Exists)
        {
            RemoveEmptyPublisherFolder(dir.Parent);
            return new(item, RemovalStatus.Deleted);
        }
        return SchedulePending(item, dir);
    }

    /// <summary>尽量删除整棵目录树。链接只删自身；删不掉的留给重启删除处理。</summary>
    private static void TryDeleteTree(DirectoryInfo dir)
    {
        foreach (var child in FileTree.Children(dir.FullName))
        {
            if (child is DirectoryInfo sub && !FileTree.IsLink(sub)) TryDeleteTree(sub);
            else TryDelete(child);
        }
        TryDelete(dir);

        static void TryDelete(FileSystemInfo item)
        {
            try
            {
                if ((item.Attributes & FileAttributes.ReadOnly) != 0) item.Attributes &= ~FileAttributes.ReadOnly;
                if (item is DirectoryInfo d) d.Delete(false);
                else item.Delete();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }

    /// <summary>有文件被占用：能删的已经删了，剩下的登记到重启时删除。</summary>
    private static RemovalResult SchedulePending(LeftoverItem item, DirectoryInfo dir)
    {
        var rest = FileTree.Walk(dir.FullName, includeLinks: true).ToList();
        var files = rest.OfType<FileInfo>().Select(f => f.FullName).ToList();
        // 子目录必须先于父目录登记，否则重启时父目录非空会删除失败。
        var folders = rest.OfType<DirectoryInfo>().Select(d => d.FullName).OrderByDescending(p => p.Length).Append(dir.FullName).ToList();
        var ok = files.Concat(folders).Aggregate(true, (all, p) => NativeMethods.DeleteOnReboot(p) && all);
        return ok
            ? new(item, RemovalStatus.PendingReboot, (files.Count > 0 ? $"{files.Count} 个文件" : "文件夹") + "被占用，将在重启后永久删除")
            : new(item, RemovalStatus.Failed, "文件被占用，且无法登记重启删除");
    }

    private void RemoveEmptyPublisherFolder(DirectoryInfo? parent)
    {
        // 只清理“应用根目录\厂商”这一层的空文件夹。
        if (parent?.Parent is not { } root || !layout.ApplicationRoots.Any(r => PathUtil.Same(r, root.FullName))) return;
        if (!guard.CanDeleteFolder(parent.FullName)) return;
        try { if (parent.Exists && !parent.EnumerateFileSystemInfos().Any()) parent.Delete(false); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
    }

    private RemovalResult RemoveFile(LeftoverItem item)
    {
        if (!guard.CanDeleteFile(item.Path)) return new(item, RemovalStatus.Refused);
        if (!File.Exists(item.Path)) return new(item, RemovalStatus.AlreadyGone);
        if (UseRecycleBin) _currentRecycled = NativeMethods.MoveToRecycleBin(item.Path);
        else File.Delete(item.Path);
        if (!File.Exists(item.Path)) return new(item, RemovalStatus.Deleted);
        return NativeMethods.DeleteOnReboot(item.Path)
            ? new(item, RemovalStatus.PendingReboot, "文件被占用")
            : new(item, RemovalStatus.Failed, "文件被占用");
    }

    // ---- 注册表 ----

    private RemovalResult RemoveKey(LeftoverItem item)
    {
        if (item.Key is null || !guard.CanDeleteKey(item.Key)) return new(item, RemovalStatus.Refused);
        if (!item.Key.Exists()) return new(item, RemovalStatus.AlreadyGone);
        RegistryBackup.Save(item.Key, null, NextBackupFile(item.Key.Path.Split('\\')[^1], ".reg"));
        using var root = RegistryKey.OpenBaseKey(item.Key.Hive, RegistryView.Registry64);
        root.DeleteSubKeyTree(item.Key.Path, throwOnMissingSubKey: false);
        return new(item, RemovalStatus.Deleted);
    }

    private RemovalResult RemoveValue(LeftoverItem item)
    {
        if (item.Key is null || !guard.CanDeleteValue(item.Key, item.ValueName)) return new(item, RemovalStatus.Refused);
        using var key = item.Key.Open(writable: true);
        if (key?.GetValue(item.ValueName) is null) return new(item, RemovalStatus.AlreadyGone);
        RegistryBackup.Save(item.Key, item.ValueName, NextBackupFile(item.ValueName!, ".reg"));
        key.DeleteValue(item.ValueName!, false);
        return new(item, RemovalStatus.Deleted);
    }

    // ---- 服务与计划任务 ----

    internal static bool IsServiceName(string name) => name.Length > 0 && name.IndexOfAny(['\\', '/', '"']) < 0;

    internal static RegistryKeyRef ServiceKey(string name) => new(RegistryHive.LocalMachine, $@"SYSTEM\CurrentControlSet\Services\{name}");

    /// <summary>任务对应的文件；不在任务目录里，或属于 Windows 自带的任务时返回 null。</summary>
    internal static string? TaskFile(SystemLayout layout, string name)
    {
        var file = Path.GetFullPath(layout.TasksFolder + "\\" + name.TrimStart('\\'));
        return PathUtil.IsInside(file, layout.TasksFolder) && !PathUtil.SameOrInside(file, Path.Combine(layout.TasksFolder, "Microsoft")) ? file : null;
    }

    private RemovalResult RemoveService(LeftoverItem item)
    {
        if (!IsServiceName(item.Path)) return new(item, RemovalStatus.Refused);
        var keyRef = ServiceKey(item.Path);
        using (var key = keyRef.Open())
        {
            if (key is null) return new(item, RemovalStatus.AlreadyGone);
            if (key.GetValue("Type") is not int type || (type & 0x30) == 0 || (type & 0x0F) != 0) return new(item, RemovalStatus.Refused, "驱动服务");
        }
        RegistryBackup.Save(keyRef, null, NextBackupFile($"service-{item.Path}", ".reg"));
        SystemTool.Run("sc.exe", "stop", item.Path);
        var code = SystemTool.Run("sc.exe", "delete", item.Path);
        if (!keyRef.Exists()) return new(item, RemovalStatus.Deleted);
        // 服务仍被占用时，系统会标记为待删除，重启后消失（1072 = 已标记删除）。
        return code is 0 or 1072 ? new(item, RemovalStatus.PendingReboot, "服务已标记删除") : new(item, RemovalStatus.Failed, $"sc.exe 返回 {code}");
    }

    private RemovalResult RemoveTask(LeftoverItem item)
    {
        if (TaskFile(layout, item.Path) is not { } file) return new(item, RemovalStatus.Refused);
        if (!File.Exists(file)) return new(item, RemovalStatus.AlreadyGone);
        File.Copy(file, NextBackupFile($"task-{Compat.FileName(file)}", ".xml"));
        var code = SystemTool.Run("schtasks.exe", "/delete", "/tn", item.Path, "/f");
        return File.Exists(file) ? new(item, RemovalStatus.Failed, $"schtasks.exe 返回 {code}") : new(item, RemovalStatus.Deleted);
    }

    // ---- 快捷方式 ----

    private RemovalResult FixShortcut(LeftoverItem item)
    {
        if (!item.Path.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase) || !File.Exists(item.Path)) return new(item, RemovalStatus.AlreadyGone);
        return ShellLink.RunSta(() =>
        {
            if (ShellLink.Read(item.Path) is not { } link) return new RemovalResult(item, RemovalStatus.Failed, "无法读取快捷方式");
            File.Copy(item.Path, NextBackupFile(Compat.FileStem(item.Path), ".lnk"));
            ShellLink.SetArguments(item.Path, BrowserShortcutScanner.StripUrls(link.Arguments));
            return new RemovalResult(item, RemovalStatus.Deleted, "已去除启动网址");
        });
    }

    private string EnsureBackupFolder()
    {
        if (_backupFolder is null)
        {
            _backupFolder = Path.Combine(BackupRoot, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
            Directory.CreateDirectory(_backupFolder);
        }
        return _backupFolder;
    }

    private string NextBackupFile(string name, string extension)
    {
        var safe = string.Concat(name.Select(c => Path.GetInvalidFileNameChars().Contains(c) ? '_' : c));
        if (safe.Length > 60) safe = safe[..60];
        _currentBackup = $"{++_backupIndex:000}-{safe}{extension}";
        return Path.Combine(EnsureBackupFolder(), _currentBackup);
    }
}
