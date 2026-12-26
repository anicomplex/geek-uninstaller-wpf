using Microsoft.Win32;

namespace PureUninstaller.Tests;

/// <summary>用临时目录伪造一套系统目录，用唯一前缀的 HKCU 键做注册表测试，不碰本机真实数据。</summary>
public sealed class Sandbox : IDisposable
{
    public string Id { get; } = "Zq" + Guid.NewGuid().ToString("N")[..8];
    public string Root { get; }
    public SystemLayout Layout { get; }
    public SafetyGuard Guard { get; }
    private readonly List<string> _keys = [];

    public Sandbox()
    {
        Root = Path.Combine(Path.GetTempPath(), "pu-tests", Id);
        string D(params string[] parts) => Directory.CreateDirectory(Path.Combine([Root, .. parts])).FullName;
        var profile = D("Users", "me");
        Layout = new SystemLayout
        {
            Windows = D("Windows"), ProgramFiles = D("Program Files"), ProgramFilesX86 = D("Program Files (x86)"),
            ProgramData = D("ProgramData"), UserProfile = profile,
            Roaming = D("Users", "me", "AppData", "Roaming"), Local = D("Users", "me", "AppData", "Local"),
            UserStartMenu = D("Users", "me", "AppData", "Roaming", "Microsoft", "Windows", "Start Menu"),
            CommonStartMenu = D("ProgramData", "Microsoft", "Windows", "Start Menu"),
            UserDesktop = D("Users", "me", "Desktop"), CommonDesktop = D("Users", "Public", "Desktop"),
            OtherProtected = [D("Users", "me", "Documents"), D("Users", "me", "Downloads")],
        };
        Directory.CreateDirectory(Path.Combine(Layout.UserStartMenu, "Programs"));
        Directory.CreateDirectory(Path.Combine(Layout.CommonStartMenu, "Programs"));
        Directory.CreateDirectory(Layout.TasksFolder);
        Guard = new SafetyGuard(Layout, @"C:\NotHere\PureUninstaller");
    }

    public string MakeFile(string path, string content = "x")
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, content);
        return path;
    }

    public RegistryKeyRef MakeKey(string underSoftware, params (string Name, object Value)[] values)
    {
        using var key = Registry.CurrentUser.CreateSubKey(@"SOFTWARE\" + underSoftware);
        foreach (var (name, value) in values) key.SetValue(name, value);
        _keys.Add(@"SOFTWARE\" + underSoftware);
        return new RegistryKeyRef(RegistryHive.CurrentUser, @"SOFTWARE\" + underSoftware);
    }

    public InstalledApp MakeApp(string name, string? dir = null, string publisher = "", string? uninstall = null, bool register = true)
    {
        var key = register ? MakeKey($@"Microsoft\Windows\CurrentVersion\Uninstall\{Id}-{Guid.NewGuid():N}", ("DisplayName", name)) : null;
        return new InstalledApp { Id = key?.ToString() ?? name, Name = name, InstallLocation = dir, Publisher = publisher, UninstallString = uninstall, RegistryKey = key };
    }

    public LeftoverScanner Scanner => new(Layout, Guard);
    public LeftoverRemover Remover(bool recycle = false) => new(Layout, Guard) { UseRecycleBin = recycle, BackupRoot = Path.Combine(Root, "Backup") };

    public void Dispose()
    {
        foreach (var key in _keys) Registry.CurrentUser.DeleteSubKeyTree(key, false);
        try { Directory.Delete(Root, true); } catch (IOException) { } catch (UnauthorizedAccessException) { }
    }
}
