using Microsoft.Win32;

namespace PureUninstaller.Core.Models;

public enum AppKind { Desktop, Store }

public enum InstallerType { Unknown, Msi, Nsis, Inno, InstallShield, WixBurn, Squirrel, Store }

/// <summary>注册表项的位置。始终使用 64 位视图，32 位程序的键以显式的 WOW6432Node 表示。</summary>
public sealed record RegistryKeyRef(RegistryHive Hive, string Path)
{
    public string HiveShortName => Hive switch
    {
        RegistryHive.LocalMachine => "HKLM",
        RegistryHive.CurrentUser => "HKCU",
        _ => Hive.ToString(),
    };

    public string HiveFullName => Hive switch
    {
        RegistryHive.LocalMachine => "HKEY_LOCAL_MACHINE",
        RegistryHive.CurrentUser => "HKEY_CURRENT_USER",
        _ => Hive.ToString(),
    };

    public string FullPath => $@"{HiveFullName}\{Path}";

    public RegistryKey? Open(bool writable = false)
    {
        using var root = RegistryKey.OpenBaseKey(Hive, RegistryView.Registry64);
        return root.OpenSubKey(Path, writable);
    }

    public bool Exists()
    {
        try
        {
            using var key = Open();
            return key is not null;
        }
        catch (System.Security.SecurityException) { return true; }
        catch (UnauthorizedAccessException) { return true; }
    }

    public override string ToString() => $@"{HiveShortName}\{Path}";
}

public sealed class InstalledApp
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public AppKind Kind { get; init; } = AppKind.Desktop;
    public string Version { get; init; } = "";
    public string Publisher { get; init; } = "";
    public string? InstallLocation { get; init; }
    public string? UninstallString { get; init; }
    public string? QuietUninstallString { get; init; }
    public string? ModifyPath { get; init; }
    public string? DisplayIcon { get; init; }
    public string? Url { get; init; }
    public DateTime? InstallDate { get; init; }
    public long SizeBytes { get; set; }
    /// <summary>最近使用时间和次数，还没读取时为空。</summary>
    public Services.AppUsage? Usage { get; set; }
    public RegistryKeyRef? RegistryKey { get; init; }
    public bool IsMsi { get; init; }
    public bool Is32Bit { get; init; }
    /// <summary>安装目录由用户亲自指定，不必再用名称核对。</summary>
    public bool LocationConfirmed { get; set; }
    /// <summary>商店应用的完整包名。</summary>
    public string? PackageFullName { get; init; }
    public string? PackageFamilyName { get; init; }

    /// <summary>注册表子键名（可能是 GUID，也可能是产品名）。</summary>
    public string KeyName => RegistryKey?.Path[(RegistryKey.Path.LastIndexOf('\\') + 1)..] ?? "";

    public override string ToString() => Name;
}
