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

    /// <summary>真的清理一遍这台电脑，只在用完就销毁的 GitHub Actions 机器上运行。</summary>
    [Fact]
    public void Everything_the_cleaner_lists_can_really_be_cleaned()
    {
        RequireWindows();
        var report = Environment.GetEnvironmentVariable("PU_TEST_CLEAN");
        Assert.SkipWhen(string.IsNullOrEmpty(report), "没有设置 PU_TEST_CLEAN");
        void Write(string text) => File.AppendAllText(report, text + Environment.NewLine);

        var layout = SystemLayout.Current;
        using var box = new Sandbox();
        var download = box.MakeFile(Path.Combine(layout.Windows, "SoftwareDistribution", "Download", box.Id, "x.cab"), new string('x', 200_000));
        var recent = Path.Combine(layout.Roaming, "Microsoft", "Windows", "Recent", box.Id + ".lnk");
        ShellLink.RunSta(() => { ShellLink.Create(recent, download); return 0; });
        var broken = Path.Combine(layout.UserDesktop, box.Id + ".lnk");
        ShellLink.RunSta(() => { ShellLink.Create(broken, Path.Combine(layout.ProgramFiles, box.Id, "gone.exe")); return 0; });
        var document = box.MakeFile(Path.Combine(layout.UserProfile, "Documents", box.Id + ".tmp"));
        var watch = Stopwatch.StartNew();
        Write($"正在安装更新：{JunkCleaner.IsInstallingUpdate()}，{watch.Elapsed.TotalSeconds:0.0} 秒");
        watch.Restart();
        var last = "";
        // 这台机器常常在等待重启。它用完就销毁，所以不拦着，好验证停止更新服务和删除这一步
        var cleaner = new JunkCleaner(layout) { UpdatePending = () => false };
        var groups = cleaner.Scan(new Direct(s => { if (watch.ElapsedMilliseconds > 2000) Write($"  {last} 用了 {watch.Elapsed.TotalSeconds:0.0} 秒"); last = s; watch.Restart(); }));
        Assert.All(new[] { "update", "recent", "shortcuts" }, id => Assert.Contains(groups, g => g.Id == id));
        foreach (var g in groups)
        {
            // 清理组件存储要很久
            if (g.Id == "windows-Update Cleanup") { Write($"{g.Title}：{PathUtil.FormatSize(g.Size)}，不清理"); continue; }
            watch.Restart();
            var r = cleaner.Clean([g]);
            Write($"{g.Section} / {g.Title}：{PathUtil.FormatSize(g.Size)}，{g.Count} {g.Unit}；释放 {PathUtil.FormatSize(r.Freed)}，跳过 {r.Skipped}，{watch.Elapsed.TotalSeconds:0.0} 秒 {string.Join("；", r.Problems)}");
        }
        watch.Restart();
        var left = cleaner.Scan();
        Write($"再次扫描 {watch.Elapsed.TotalSeconds:0.0} 秒，还剩：" + string.Join("、", left.Select(g => $"{g.Title} {PathUtil.FormatSize(g.Size)}")));
        Assert.False(File.Exists(download));
        Assert.True(File.Exists(Path.Combine(layout.Windows, "SoftwareDistribution", "DataStore", "DataStore.edb")));
        Assert.False(File.Exists(recent) || File.Exists(broken));
        Assert.True(File.Exists(document));
        File.Delete(document);
    }

    private sealed class Direct(Action<string> action) : IProgress<string>
    {
        public void Report(string value) => action(value);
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

    [Fact]
    public void Windows_usage_records_are_readable()
    {
        RequireWindows();
        var layout = SystemLayout.Current;
        Assert.Equal(Path.Combine(layout.ProgramFiles, "a.exe"), UsageReader.Resolve(@"{6D809377-6AF0-444B-8957-A3773F02200E}\a.exe"));
        var reader = new UsageReader(layout, SafetyGuard.Current);
        var apps = RegistryAppProvider.GetApps();
        var usage = reader.Read(apps);
        Assert.Equal(apps.Count, usage.Count);
        var (launches, runs) = (reader.Launches(), reader.Runs());
        Assert.All(runs.Where(r => r.Name.Contains('\\')), r => Assert.Matches(@"^[A-Z]:\\", r.Name));
        var links = ShellLink.RunSta(() => LeftoverScanner.EnumerateShortcuts(layout).Select(ShellLink.Read).OfType<ShortcutInfo>().ToList());
        // 写进日志，CI 结束时会打印出来。
        var output = new { WriteLine = (Action<string>)Log.Info };
        output.WriteLine($"打开记录 {launches.Count}，运行记录 {runs.Count}，带标识的快捷方式 {links.Count(l => l.AppId.Length > 0)}/{links.Count}");
        foreach (var l in launches.Take(15)) output.WriteLine($"  {l}");
        foreach (var r in runs.Take(15)) output.WriteLine($"  {r}");
        foreach (var l in links.Where(l => l.AppId.Length > 0).Take(8)) output.WriteLine($"  {l.AppId} → {l.Target}");
        foreach (var app in apps.Where(a => usage[a.Id].Last is not null)) output.WriteLine($"  {app.Name}：{usage[app.Id].Text(DateTime.Now)}");
        Assert.Contains(links, l => l.AppId.Length > 0);
    }

    /// <summary>
    /// 用真实软件走一遍：安装、完整备份、运行它自己的卸载程序、还原，还原后能运行，也能再次正常卸载。
    /// 安装包由 CI 下载，路径放在环境变量里。会真的安装软件，本机默认跳过。
    /// </summary>
    [Theory]
    [InlineData("PU_TEST_MSI", "gsudo", "gsudo.exe", "i", "/qn /norestart")]
    [InlineData("PU_TEST_NSIS", "Notepad++", "notepad++.exe", "", "/S")]
    public async Task Real_software_is_fully_restored(string variable, string name, string program, string mode, string arguments)
    {
        RequireWindows();
        var setup = Environment.GetEnvironmentVariable(variable);
        Assert.SkipWhen(string.IsNullOrEmpty(setup) || !File.Exists(setup), $"没有设置 {variable}");
        var output = TestContext.Current.TestOutputHelper!;
        InstalledApp? Find() => RegistryAppProvider.GetApps().FirstOrDefault(a => a.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase));
        Assert.SkipWhen(Find() is not null, $"本机已经装有 {name}");
        using var box = new Sandbox();
        var runner = new UninstallRunner();
        var install = mode == "i" ? new CommandLine("msiexec.exe", $"/i \"{setup}\" {arguments}") : new CommandLine(setup!, arguments);
        Assert.Equal(RunOutcome.Exited, (await runner.RunAsync(install, () => true, TimeSpan.FromMinutes(3), default)).Outcome);
        var app = Find() ?? throw new InvalidOperationException("没有装上");
        var folder = Path.Combine(SystemLayout.Current.ProgramFiles, name);
        var exe = FileTree.Walk(folder).First(f => f.Name.Equals(program, StringComparison.OrdinalIgnoreCase)).FullName;
        static string MachinePath() { using var key = Microsoft.Win32.Registry.LocalMachine.OpenSubKey(@"SYSTEM\CurrentControlSet\Control\Session Manager\Environment"); return (string)key!.GetValue("Path", "", Microsoft.Win32.RegistryValueOptions.DoNotExpandEnvironmentNames); }
        var path = MachinePath();
        if (mode == "i") Assert.Contains("gsudo", path);
        // 系统每次写入应用包的权限时顺序不同，按内容比较。拒绝项单独排在前面，不会和允许项混在一起。
        static string Rules(FileInfo file)
        {
            var sddl = file.GetAccessControl(System.Security.AccessControl.AccessControlSections.Access).GetSecurityDescriptorSddlForm(System.Security.AccessControl.AccessControlSections.Access);
            var cut = sddl.IndexOf('(');
            return cut < 0 ? sddl : sddl[..cut] + string.Join(")(", sddl[cut..].Trim('(', ')').Split([")("], StringSplitOptions.None).OrderBy(r => r.StartsWith("D;") || r.StartsWith("XD;") ? 0 : 1).ThenBy(r => r, StringComparer.Ordinal));
        }
        static string Hash(string file)
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            using var stream = File.OpenRead(file);
            return BitConverter.ToString(hash.ComputeHash(stream));
        }
        SortedDictionary<string, string> Snapshot() => new(FileTree.Walk(folder).OfType<FileInfo>().ToDictionary(f => f.FullName,
            f => $"{Hash(f.FullName)}|{f.Length}|{f.CreationTimeUtc:o}|{f.LastWriteTimeUtc:o}|{f.Attributes & (FileAttributes.ReadOnly | FileAttributes.Hidden)}|{Rules(f)}"));
        var before = Snapshot();
        var packages = ExternalPackages.List().Where(p => PathUtil.SameOrInside(p.Folder, folder)).ToList();
        output.WriteLine("右键菜单组件：" + string.Join("；", packages));
        Assert.NotEmpty(before);
        if (program == "notepad++.exe" && Environment.OSVersion.Version.Build >= 22000) Assert.NotEmpty(packages);

        var store = AppBackupStore.Default;
        SavedApp? saved = null;
        try
        {
            var options = new UninstallOptions { Silent = true, AutoClean = true, FullBackup = true };
            var engine = new UninstallEngine(SystemLayout.Current, SafetyGuard.Current, runner, RegistryAppProvider.GetApps) { BackupRoot = Path.Combine(box.Root, "Backup") };
            engine.LogLine += line => output.WriteLine(line);
            var job = new UninstallJob { App = app };
            await engine.RunAsync([job], options, default);
            Assert.True(job.Status == JobStatus.Succeeded && job.Backup is not null, job.Message);
            job.Backup!.Settle();
            Assert.False(File.Exists(exe));
            Assert.Null(Find());

            saved = store.Load().First(s => s.Name == app.Name);
            output.WriteLine("未备份：" + string.Join("；", saved.Missing));
            Assert.Empty(saved.Missing);
            var removed = RegistryTree.Load(Path.Combine(saved.Folder, "registry.reg"));
            output.WriteLine($"注册表 {removed.Count} 项：\n" + string.Join("\n", removed.Take(80).Select(k => k.Key)));
            var result = store.Restore(saved);
            Assert.True(result.Ok, string.Join("\n", result.Failed));

            var after = Snapshot();
            var different = before.Keys.Union(after.Keys).Select(f => (File: f, Old: before.TryGetValue(f, out var o) ? o : "没有", New: after.TryGetValue(f, out var n) ? n : "没有"))
                .Where(d => d.Old != d.New).Select(d => $"{d.File}\n  原来 {d.Old}\n  现在 {d.New}").ToList();
            Assert.True(different.Count == 0, $"{different.Count} 个文件不同：\n" + string.Join("\n", different.Take(6)));
            Assert.Equal(path, MachinePath());
            Assert.Equal(packages, ExternalPackages.List().Where(p => PathUtil.SameOrInside(p.Folder, folder)));
            Assert.Equal(app.Version, Find()?.Version);
            foreach (var key in removed)
            {
                using var live = key.Key.Open();
                Assert.True(live is not null, key.Key.ToString());
                foreach (var value in key.Values) Assert.True(live!.GetValueNames().Contains(value.Name), $"{key.Key} → {value.Name}");
            }
            if (mode == "i") Assert.Equal(0, (await runner.RunAsync(new CommandLine(exe, "--version"), () => true, TimeSpan.FromSeconds(20), default)).ExitCode);
            else Assert.True(System.Diagnostics.FileVersionInfo.GetVersionInfo(exe).FileVersion?.Length > 0);

            // 还原后的软件仍能用它自己的卸载程序卸掉，说明安装登记也是完整的。
            job = new UninstallJob { App = Find()! };
            await engine.RunAsync([job], options with { FullBackup = false }, default);
            Assert.True(job.Status == JobStatus.Succeeded, job.Message);
            Assert.False(File.Exists(exe));
        }
        finally { if (saved is not null) store.Delete(store.Load().First(s => s.Id == saved.Id)); }
        Assert.DoesNotContain(store.Load(), s => s.Id == saved!.Id);
    }

    [Fact]
    public void Backup_folder_belongs_to_administrators_and_forged_ones_are_ignored()
    {
        RequireWindows();
        using var box = new Sandbox();
        var root = Path.Combine(box.Root, "Protected");
        var store = new AppBackupStore(box.Layout, box.Guard, root, protect: true) { RegistryRoots = [new(Microsoft.Win32.RegistryHive.CurrentUser, "Environment")] };
        var dir = Path.Combine(box.Layout.ProgramFiles, box.Id);
        var file = box.MakeFile(Path.Combine(dir, "a.exe"), "a");
        var running = store.Create(box.MakeApp(box.Id, dir), [], []);
        running.Complete();
        Assert.Single(store.Load());
        var security = new DirectoryInfo(root).GetAccessControl();
        Assert.True(security.AreAccessRulesProtected);
        using (var user = System.Security.Principal.WindowsIdentity.GetCurrent()) security.SetOwner(user.User!);
        new DirectoryInfo(root).SetAccessControl(security);
        using var me = System.Security.Principal.WindowsIdentity.GetCurrent();
        if (!me.User!.IsWellKnown(System.Security.Principal.WellKnownSidType.LocalSystemSid)) Assert.Empty(store.Load());
        running.Discard();
        Assert.True(File.Exists(file));
    }
}
