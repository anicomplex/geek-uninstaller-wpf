using System.Diagnostics;
using System.Runtime.InteropServices;

namespace PureUninstaller.Tests;

/// <summary>依赖真实 Windows 组件的测试，在 Wine 下跳过，由 GitHub Actions 执行。只操作自己创建的随机命名对象。</summary>
public class RealWindowsTests
{
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode)] private static extern IntPtr GetModuleHandleW(string name);
    [DllImport("kernel32.dll", CharSet = CharSet.Ansi)] private static extern IntPtr GetProcAddress(IntPtr module, string name);

    public static bool IsWine { get; } = GetProcAddress(GetModuleHandleW("ntdll.dll"), "wine_get_version") != IntPtr.Zero;

    private static void RequireWindows() => Assert.SkipWhen(IsWine, "需要真实的 Windows");

    private static RecoveryCenter Center(Sandbox box) => new(SystemLayout.Current, SafetyGuard.Current, Path.Combine(box.Root, "Backup"), RecycleBin.Current);
    private static LeftoverRemover Remover(Sandbox box) => new(SystemLayout.Current, SafetyGuard.Current) { BackupRoot = Path.Combine(box.Root, "Backup") };

    private static void RestoreAll(Sandbox box)
    {
        var center = Center(box);
        var session = Assert.Single(center.Load());
        Assert.All(center.Inspect(session), i => Assert.True(i.State == RestoreState.Available, i.Note));
        Assert.All(center.Restore(session, session.Items).Results, r => Assert.True(r.Ok, r.Message));
    }

    [Fact]
    public void Folder_and_file_come_back_from_the_real_recycle_bin()
    {
        RequireWindows();
        using var box = new Sandbox();
        var folder = Path.Combine(SystemLayout.Current.ProgramData, box.Id);
        var file = Path.Combine(SystemLayout.Current.Roaming, box.Id + ".txt");
        try
        {
            box.MakeFile(Path.Combine(folder, "子目录", "a.txt"), "内容");
            box.MakeFile(file, "单个文件");
            var results = Remover(box).Remove([new() { Kind = LeftoverKind.Folder, Path = folder }, new() { Kind = LeftoverKind.File, Path = file }]);
            Assert.All(results, r => Assert.True(r.Status == RemovalStatus.Deleted, r.Message));
            Assert.False(Directory.Exists(folder) || File.Exists(file));
            RestoreAll(box);
            Assert.Equal("内容", File.ReadAllText(Path.Combine(folder, "子目录", "a.txt")));
            Assert.Equal("单个文件", File.ReadAllText(file));
        }
        finally
        {
            if (Directory.Exists(folder)) Directory.Delete(folder, true);
            File.Delete(file);
        }
    }

    [Fact]
    public void Service_is_switched_removed_and_restored()
    {
        RequireWindows();
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Root, "svc.exe"));
        Assert.Equal(0, SystemTool.Run("sc.exe", "create", box.Id, "binPath=", exe, "start=", "delayed-auto"));
        try
        {
            var manager = new StartupManager(SystemLayout.Current, SafetyGuard.Current, Path.Combine(box.Root, "startup.json"));
            StartupItem Item() => manager.Scan([]).Single(i => i.Kind == StartupKind.Service && i.Location == box.Id);
            Assert.True(Item().IsEnabled);
            Assert.Equal("", manager.SetEnabled(Item(), false));
            Assert.False(Item().IsEnabled);
            Assert.Equal("", manager.SetEnabled(Item(), true));
            Assert.Equal((true, "开机后延迟启动"), (Item().IsEnabled, Item().When));

            var before = RegistryBackup.Export(LeftoverRemover.ServiceKey(box.Id));
            var result = Remover(box).Remove([Item().Entry])[0];
            Assert.True(result.Status == RemovalStatus.Deleted, result.Message);
            RestoreAll(box);
            Assert.Equal(before, RegistryBackup.Export(LeftoverRemover.ServiceKey(box.Id)));
        }
        finally
        {
            SystemTool.Run("sc.exe", "delete", box.Id);
            Microsoft.Win32.Registry.LocalMachine.DeleteSubKeyTree(LeftoverRemover.ServiceKey(box.Id).Path, false);
        }
    }

    [Fact]
    public void Task_is_switched_removed_and_restored()
    {
        RequireWindows();
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Root, "job.exe"));
        Assert.Equal(0, SystemTool.Run("schtasks.exe", "/create", "/tn", @"\" + box.Id, "/tr", exe, "/sc", "ONLOGON", "/f"));
        try
        {
            var manager = new StartupManager(SystemLayout.Current, SafetyGuard.Current, Path.Combine(box.Root, "startup.json"));
            StartupItem Item() => manager.Scan([]).Single(i => i.Location == @"\" + box.Id);
            Assert.Equal((true, "登录时"), (Item().IsEnabled, Item().When));
            Assert.Equal("", manager.SetEnabled(Item(), false));
            Assert.False(Item().IsEnabled);
            var result = Remover(box).Remove([Item().Entry])[0];
            Assert.True(result.Status == RemovalStatus.Deleted, result.Message);
            RestoreAll(box);
            Assert.False(Item().IsEnabled);
            Assert.Equal(exe, Item().Executable, ignoreCase: true);
        }
        finally { SystemTool.Run("schtasks.exe", "/delete", "/tn", @"\" + box.Id, "/f"); }
    }

    [Fact]
    public void Store_apps_are_listed()
    {
        RequireWindows();
        var apps = StoreAppProvider.GetApps();
        Assert.All(apps, a => Assert.False(string.IsNullOrWhiteSpace(a.Name) || a.PackageFullName is null));
        TestContext.Current.SendDiagnosticMessage($"商店应用 {apps.Count} 个");
    }

    [Fact]
    public void Report_self_check_passes()
    {
        RequireWindows();
        var report = new ReportBuilder(SystemLayout.Current, SafetyGuard.Current, Redactor.Current).Build(new ReportOptions { AppVersion = "test", Settings = new AppSettings() });
        var failed = report.Split('\n').Where(l => l.StartsWith("| ") && (l.Contains("| 失败 |") || l.Contains("| 超时 |"))).ToList();
        Assert.True(failed.Count == 0, string.Join("\n", failed));
        Assert.DoesNotContain("这一部分收集失败", report);
    }

    [Fact]
    public void Window_is_identified()
    {
        RequireWindows();
        using var process = Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "charmap.exe")))!;
        try
        {
            for (var i = 0; i < 50 && process.MainWindowHandle == IntPtr.Zero; i++) { Thread.Sleep(200); process.Refresh(); }
            Assert.SkipWhen(process.MainWindowHandle == IntPtr.Zero, "没有交互式桌面");
            var target = WindowInspector.Describe(process.MainWindowHandle);
            Assert.EndsWith("charmap.exe", target!.ProcessPath, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(PopupOwner.Windows, WindowInspector.Analyze(target, [], [], SystemLayout.Current, SafetyGuard.Current).Owner);
        }
        finally { process.Kill(); }
    }
}
