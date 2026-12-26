using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>
/// 删除操作的最后一道闸门。扫描阶段用它过滤候选项，真正删除前还会再检查一次。
/// 原则：拿不准就拒绝。
/// </summary>
public sealed class SafetyGuard
{
    private static readonly HashSet<string> DriveRootBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "Windows", "Windows.old", "Program Files", "Program Files (x86)", "ProgramData", "Users", "PerfLogs",
        "Recovery", "$Recycle.Bin", "System Volume Information", "Documents and Settings", "Boot", "EFI",
        "$WinREAgent", "$WINDOWS.~BT", "$Windows.~WS", "MSOCache", "Config.Msi", "OneDriveTemp",
    };

    private static readonly HashSet<string> ProgramFilesBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "Common Files", "WindowsApps", "ModifiableWindowsApps", "Internet Explorer", "Windows Defender",
        "Windows Defender Advanced Threat Protection", "Windows Mail", "Windows Media Player", "Windows NT",
        "Windows Photo Viewer", "Windows Portable Devices", "Windows Security", "Windows Sidebar",
        "WindowsPowerShell", "PowerShell", "Microsoft", "Microsoft Update Health Tools", "Uninstall Information",
        "dotnet", "Reference Assemblies", "MSBuild", "Microsoft.NET", "InstallShield Installation Information", "Drivers",
    };

    private static readonly HashSet<string> CommonFilesBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "microsoft shared", "System", "Services", "SpeechEngines", "SSL", "DESIGNER",
    };

    private static readonly HashSet<string> DataRootBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Packages", "Package Cache", "Programs", "Temp", "VirtualStore", "ConnectedDevicesPlatform",
        "Comms", "D3DSCache", "PlaceholderTileLogoFolder", "Publishers", "Application Data", "History",
        "Temporary Internet Files", "USOPrivate", "USOShared", "SoftwareDistribution", "ssh", "regid.1991-06.com.microsoft",
        "WindowsHolographicDevices", "Desktop", "Documents", "Start Menu", "Templates", "Windows", "Windows App Certification Kit",
        "Crypto", "Identities", "NVIDIA Corporation", "Intel", "AMD",
    };

    private static readonly HashSet<string> SoftwareKeyBlacklist = new(StringComparer.OrdinalIgnoreCase)
    {
        "Microsoft", "Classes", "Policies", "WOW6432Node", "RegisteredApplications", "Clients", "Windows",
        "ODBC", "OpenSSH", "Partner", "Setup", "SRS Labs", "AppDataLow", "Khronos", "Intel", "NVIDIA Corporation", "AMD", "ATI Technologies",
        "Windows NT", "DefaultUserEnvironment", "CVSM", "dotnet", "Google", "Mozilla", "Netscape", "Wine",
    };

    private const string UninstallTail = @"Microsoft\Windows\CurrentVersion\Uninstall\";
    private const string AppPathsTail = @"Microsoft\Windows\CurrentVersion\App Paths\";
    private const string FirewallRules = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\FirewallRules";

    private static readonly string[] ValueKeys =
    [
        @"Microsoft\Windows\CurrentVersion\Run",
        @"Microsoft\Windows\CurrentVersion\RunOnce",
    ];

    private readonly SystemLayout _layout;
    private readonly string? _ownDirectory;
    private readonly List<string> _protectedFolders;

    public SafetyGuard(SystemLayout layout, string? ownDirectory = null)
    {
        _layout = layout;
        _ownDirectory = PathUtil.Normalize(ownDirectory ?? AppContext.BaseDirectory);
        _protectedFolders = new[]
            {
                layout.Windows, layout.ProgramFiles, layout.ProgramFilesX86,
                Path.Combine(layout.ProgramFiles, "Common Files"), Path.Combine(layout.ProgramFilesX86, "Common Files"),
                layout.ProgramData, layout.UserProfile, Path.Combine(layout.UserProfile, "AppData"),
                layout.Roaming, layout.Local, layout.LocalLow, layout.LocalPrograms, layout.TasksFolder,
                layout.UserStartMenu, layout.CommonStartMenu,
                Path.Combine(layout.UserStartMenu, "Programs"), Path.Combine(layout.CommonStartMenu, "Programs"),
                Path.Combine(layout.UserStartMenu, "Programs", "Startup"), Path.Combine(layout.CommonStartMenu, "Programs", "Startup"),
                layout.UserDesktop, layout.CommonDesktop,
            }
            .Concat(layout.OtherProtected)
            .Select(PathUtil.Normalize).OfType<string>()
            .Distinct(StringComparer.OrdinalIgnoreCase).ToList();
    }

    public static SafetyGuard Current { get; } = new(SystemLayout.Current, Path.GetDirectoryName(Environment.ProcessPath));

    public bool CanDeleteFolder(string? path) => CanDeletePath(path, isFile: false);

    public bool CanDeleteFile(string? path) => CanDeletePath(path, isFile: true);

    private bool CanDeletePath(string? path, bool isFile)
    {
        if (PathUtil.Normalize(path) is not { } full || full.Length <= 3) return false;
        // 路径里仍有短文件名段，说明无法确认真实位置。
        var segments = full[3..].Split('\\');
        if (segments.Any(s => s.Length == 0 || s is "." or "..")) return false;

        // 关键目录本身，或者包含关键目录的上级目录。
        if (_protectedFolders.Any(p => PathUtil.SameOrInside(p, full))) return false;
        if (_ownDirectory is not null && PathUtil.SameOrInside(_ownDirectory, full)) return false;

        if (DriveRootBlacklist.Contains(segments[0]))
        {
            // 系统目录以外，Program Files / ProgramData / Users 下的内容由后面的规则细分。
            if (!IsUnderKnownRoot(full)) return false;
        }

        if (PathUtil.IsInside(full, _layout.Windows)) return false;

        // 快捷方式目录在 ProgramData\Microsoft 与 AppData\Microsoft 里面，要先放行。
        if (_layout.StartMenus.Concat(_layout.Desktops).Any(r => PathUtil.IsInside(full, r))) return true;
        if (isFile && PathUtil.IsInside(full, Path.Combine(_layout.Roaming, @"Microsoft\Internet Explorer\Quick Launch"))) return true;

        foreach (var pf in new[] { _layout.ProgramFiles, _layout.ProgramFilesX86 })
        {
            var common = Path.Combine(pf, "Common Files");
            if (PathUtil.IsInside(full, common))
                return !CommonFilesBlacklist.Contains(FirstSegment(full, common));
            if (PathUtil.IsInside(full, pf))
                return !ProgramFilesBlacklist.Contains(FirstSegment(full, pf));
        }

        // Local\Programs 比 Local 更具体，需先判断。
        if (PathUtil.IsInside(full, _layout.LocalPrograms))
            return !FirstSegment(full, _layout.LocalPrograms).Equals("Common", StringComparison.OrdinalIgnoreCase);

        foreach (var root in new[] { _layout.ProgramData, _layout.Roaming, _layout.Local, _layout.LocalLow })
        {
            if (PathUtil.IsInside(full, root))
                return !DataRootBlacklist.Contains(FirstSegment(full, root));
        }

        return true;
    }

    private bool IsUnderKnownRoot(string full) =>
        PathUtil.IsInside(full, _layout.ProgramFiles) || PathUtil.IsInside(full, _layout.ProgramFilesX86)
        || PathUtil.IsInside(full, _layout.ProgramData) || PathUtil.IsInside(full, _layout.UserProfile)
        || _layout.Desktops.Any(d => PathUtil.IsInside(full, d));

    private static string FirstSegment(string full, string root)
    {
        var rest = full[(root.TrimEnd('\\').Length + 1)..];
        var i = rest.IndexOf('\\');
        return i < 0 ? rest : rest[..i];
    }

    public bool CanDeleteKey(RegistryKeyRef key)
    {
        if (key.Hive is not (RegistryHive.LocalMachine or RegistryHive.CurrentUser)) return false;
        if (!TryGetSoftwareTail(key.Path, out var tail)) return false;

        foreach (var container in new[] { UninstallTail, AppPathsTail })
        {
            if (tail.StartsWith(container, StringComparison.OrdinalIgnoreCase))
                return tail.Length > container.Length && !tail[container.Length..].Contains('\\');
        }

        var segments = tail.Split('\\');
        if (segments.Length == 0 || segments.Any(string.IsNullOrWhiteSpace)) return false;
        // Google / Mozilla 等厂商键本身不能删，但允许删其下的产品子键。
        if (!SoftwareKeyBlacklist.Contains(segments[0])) return true;
        return segments.Length >= 2 && segments[0].ToLowerInvariant() is "google" or "mozilla";
    }

    public bool CanDeleteValue(RegistryKeyRef key, string? valueName)
    {
        if (string.IsNullOrEmpty(valueName)) return false;
        if (key.Hive == RegistryHive.LocalMachine && key.Path.Equals(FirewallRules, StringComparison.OrdinalIgnoreCase)) return true;
        return key.Hive is RegistryHive.LocalMachine or RegistryHive.CurrentUser
               && TryGetSoftwareTail(key.Path, out var tail)
               && ValueKeys.Any(v => tail.Equals(v, StringComparison.OrdinalIgnoreCase));
    }

    private static bool TryGetSoftwareTail(string path, out string tail)
    {
        tail = "";
        const string software = @"SOFTWARE\";
        const string wow = @"WOW6432Node\";
        if (!path.StartsWith(software, StringComparison.OrdinalIgnoreCase)) return false;
        tail = path[software.Length..];
        if (tail.StartsWith(wow, StringComparison.OrdinalIgnoreCase)) tail = tail[wow.Length..];
        return tail.Length > 0;
    }
}
