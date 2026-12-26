using System.Globalization;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>从注册表 Uninstall 键枚举桌面程序。</summary>
public static class RegistryAppProvider
{
    private const string UninstallPath = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall";
    private const string UninstallPathWow = @"SOFTWARE\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall";

    private static readonly (RegistryHive Hive, string Path, bool Is32)[] Sources =
    [
        (RegistryHive.LocalMachine, UninstallPath, false),
        (RegistryHive.LocalMachine, UninstallPathWow, true),
        (RegistryHive.CurrentUser, UninstallPath, false),
        (RegistryHive.CurrentUser, UninstallPathWow, true),
    ];

    public static List<InstalledApp> GetApps()
    {
        var result = new List<InstalledApp>();
        foreach (var (hive, path, is32) in Sources)
        {
            using var root = RegistryKey.OpenBaseKey(hive, RegistryView.Registry64);
            using var container = root.OpenSubKey(path);
            if (container is null) continue;
            foreach (var name in container.GetSubKeyNames())
            {
                try
                {
                    using var key = container.OpenSubKey(name);
                    if (key is not null && Read(key, new RegistryKeyRef(hive, $@"{path}\{name}"), name, is32) is { } app)
                        result.Add(app);
                }
                catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException)
                {
                    Log.Warn($"读取卸载项失败：{name}：{e.Message}");
                }
            }
        }

        // 同一程序可能同时写入 32 位与 64 位视图。
        return result
            .GroupBy(a => $"{a.Name}|{a.Version}|{a.UninstallString}", StringComparer.OrdinalIgnoreCase)
            .Select(g => g.First())
            .OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    private static InstalledApp? Read(RegistryKey key, RegistryKeyRef keyRef, string keyName, bool is32)
    {
        string? S(string value) => (key.GetValue(value) as string)?.Trim().Trim('\0') is { Length: > 0 } s ? s : null;
        long N(string value)
        {
            try { return key.GetValue(value) is { } v ? Convert.ToInt64(v, CultureInfo.InvariantCulture) : 0; }
            catch (Exception e) when (e is FormatException or InvalidCastException or OverflowException) { return 0; }
        }

        var displayName = S("DisplayName");
        if (displayName is null || N("SystemComponent") == 1) return null;
        if (S("ParentKeyName") is not null || S("ParentDisplayName") is not null) return null;
        if (S("ReleaseType") is "Security Update" or "Update Rollup" or "Hotfix" or "Update" or "ServicePack") return null;

        var isMsi = N("WindowsInstaller") == 1;
        var uninstall = S("UninstallString");
        var quiet = S("QuietUninstallString");
        // 没有任何卸载方式的条目通常是系统组件；但保留带安装目录的，用户可以强制卸载。
        if (uninstall is null && quiet is null && !isMsi && S("InstallLocation") is null) return null;

        return new InstalledApp
        {
            Id = keyRef.ToString(),
            Name = displayName,
            Version = S("DisplayVersion") ?? "",
            Publisher = S("Publisher") ?? "",
            InstallLocation = PathUtil.Normalize(S("InstallLocation")),
            UninstallString = uninstall,
            QuietUninstallString = quiet,
            ModifyPath = N("NoModify") == 1 ? null : S("ModifyPath"),
            DisplayIcon = S("DisplayIcon"),
            Url = S("URLInfoAbout") ?? S("HelpLink") ?? S("URLUpdateInfo"),
            InstallDate = ParseDate(S("InstallDate")) ?? NativeMethods.GetLastWriteTime(key.Handle),
            SizeBytes = Math.Max(0, N("EstimatedSize")) * 1024,
            RegistryKey = keyRef,
            IsMsi = isMsi,
            Is32Bit = is32,
        };
    }

    internal static DateTime? ParseDate(string? text)
    {
        if (text is null) return null;
        string[] formats = ["yyyyMMdd", "yyyy-MM-dd", "yyyy/MM/dd", "yyyy/M/d", "yyyy-M-d", "yyyy.MM.dd"];
        return DateTime.TryParseExact(text, formats, CultureInfo.InvariantCulture, DateTimeStyles.None, out var d)
               && d.Year is > 1995 and < 2100 ? d : null;
    }
}
