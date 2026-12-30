using System.Text;
using Microsoft.Win32;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Tests;

public class AppBackupTests
{
    private sealed class Uninstaller(Action action) : IUninstallRunner
    {
        public int Calls { get; private set; }
        public Task<RunResult> RunAsync(CommandLine command, Func<bool> isGone, TimeSpan? timeout, CancellationToken skip)
        {
            Calls++;
            action();
            return Task.FromResult(new RunResult(RunOutcome.Exited));
        }
    }

    private static AppBackupStore Store(Sandbox box) => new(box.Layout, box.Guard, Path.Combine(box.Root, "Full"), protect: false)
    {
        RegistryRoots = [new(RegistryHive.CurrentUser, "SOFTWARE")],
    };

    private static UninstallEngine Engine(Sandbox box, AppBackupStore store, IUninstallRunner runner) =>
        new(box.Layout, box.Guard, runner, () => []) { CreateRestorePoint = _ => null, BackupRoot = Path.Combine(box.Root, "Backup"), Backups = store };

    private static readonly UninstallOptions Full = new() { Silent = true, AutoClean = true, UseRecycleBin = false, FullBackup = true };

    /// <summary>安装目录、数据、开始菜单、安装缓存和散落在各处的注册表项都有的程序。</summary>
    private static (InstalledApp App, string Dir, List<string> Files, List<RegistryKeyRef> Keys) Install(Sandbox box)
    {
        var name = box.Id + " Studio";
        var dir = Path.Combine(box.Layout.ProgramFiles, name);
        // 名称各不相关的键，靠名称匹配是找不到的。
        var loose = box.MakeKey(@"Classes\CLSID\{" + System.Guid.NewGuid() + @"}\InprocServer32", ("", dir + @"\shell.dll"), ("ThreadingModel", "Apartment"));
        var assoc = box.MakeKey(@"Classes\." + box.Id.ToLowerInvariant(), ("", "Qv.Doc"), ("raw", new byte[] { 0, 1, 255 }), ("many", new[] { "a", "", "b" }), ("n", 7));
        var app = box.MakeApp(name, dir, uninstall: $"\"{Path.Combine(dir, "unins000.exe")}\"");
        List<string> files =
        [
            box.MakeFile(Path.Combine(dir, "unins000.exe"), "un"), box.MakeFile(Path.Combine(dir, "主程序.exe"), "main"), box.MakeFile(Path.Combine(dir, "lib", "只读.dll"), "ro"),
            box.MakeFile(Path.Combine(box.Layout.Roaming, name, "设置.json"), "{}"),
            box.MakeFile(Path.Combine(box.Layout.CommonStartMenu, "Programs", "别的名字", "网站.url"), "url"),
            box.MakeFile(Path.Combine(box.Layout.Windows, "Installer", "1a2b3c.msi"), "msi"),
        ];
        File.SetAttributes(files[2], FileAttributes.ReadOnly);
        Directory.CreateDirectory(Path.Combine(dir, "空目录"));
        return (app, dir, files, [loose, assoc, app.RegistryKey!]);
    }

    private static void Uninstall(IEnumerable<string> files, IEnumerable<RegistryKeyRef> keys, params string[] folders)
    {
        foreach (var file in files) { File.SetAttributes(file, FileAttributes.Normal); File.Delete(file); }
        foreach (var folder in folders) Directory.Delete(folder, true);
        foreach (var key in keys) Registry.CurrentUser.DeleteSubKeyTree(key.Path, false);
    }

    [Theory, InlineData(true), InlineData(false)]
    public async Task Software_comes_back_after_its_own_uninstaller_removed_everything(bool leavesEmptyFolder)
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var kept = box.MakeFile(Path.Combine(box.Layout.Windows, "Installer", "other.msi"), "other");
        var text = files.ToDictionary(f => f, File.ReadAllText);
        var before = keys.ToDictionary(k => k, k => RegistryBackup.Export(k));
        var store = Store(box);
        // 卸载程序只留下空的安装目录，正是只备份残留时还原不出软件的情形。
        var runner = new Uninstaller(() => { Uninstall(files, keys); if (!leavesEmptyFolder) Directory.Delete(dir, true); });
        var job = new UninstallJob { App = app };
        await Engine(box, store, runner).RunAsync([job], Full, default);
        Assert.True(job.Status == JobStatus.Succeeded, job.Message);
        Assert.Contains("已完整备份", job.Message);
        Assert.True(job.Backup!.Settle());
        Assert.False(Directory.Exists(dir));

        var saved = Assert.Single(store.Load());
        Assert.Equal(files.Count, saved.FileCount);
        Assert.Empty(saved.Missing);
        Assert.Null(AppBackupStore.Problem(saved));
        var result = store.Restore(saved);
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.Equal(files.Count, result.Files);
        Assert.All(text, f => Assert.Equal(f.Value, File.ReadAllText(f.Key)));
        Assert.True((File.GetAttributes(files[2]) & FileAttributes.ReadOnly) != 0);
        Assert.True(Directory.Exists(Path.Combine(dir, "空目录")));
        Assert.All(before, k => Assert.Equal(k.Value, RegistryBackup.Export(k.Key)));
        Assert.Equal("other", File.ReadAllText(kept));

        Assert.True(store.Load()[0].Restored);
        Assert.False(store.Restore(store.Load()[0]).Ok);
        store.Delete(store.Load()[0]);
        Assert.Empty(store.Load());
        Assert.True(File.Exists(files[1]));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    private static string Sha256(string file)
    {
        using var hash = System.Security.Cryptography.SHA256.Create();
        return BitConverter.ToString(hash.ComputeHash(File.ReadAllBytes(file)));
    }

    /// <summary>不重建文件，直接改写原来的内容。长度可以不变。</summary>
    private static void Overwrite(string file, bool sameLength)
    {
        File.SetAttributes(file, FileAttributes.Normal);
        using var stream = new FileStream(file, FileMode.Open, FileAccess.Write, FileShare.ReadWrite);
        var junk = Enumerable.Repeat((byte)'#', sameLength ? (int)stream.Length : 4096).ToArray();
        stream.Write(junk, 0, junk.Length);
    }

    /// <summary>卸载程序先把文件原地改写再删除，还原后必须和卸载前逐字节一致。</summary>
    [Theory, InlineData(true), InlineData(false)]
    public async Task Files_rewritten_before_deletion_come_back_identical(bool sameLength)
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        files.Add(box.MakeFile(Path.Combine(dir, "config.ini"), "[user]\nname=原来的设置"));
        files.Add(box.MakeFile(Path.Combine(box.Layout.Roaming, app.Name, "数据", "library.db"), new string('d', 100_000)));
        var created = new DateTime(2020, 2, 3, 4, 5, 6, DateTimeKind.Utc);
        File.SetCreationTimeUtc(files[1], created);
        File.SetLastWriteTimeUtc(files[1], created.AddDays(1));
        var keepsCreation = File.GetCreationTimeUtc(files[1]) == created; // Wine 不保存创建时间
        var before = files.ToDictionary(f => f, Sha256);
        var store = Store(box);
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() =>
        {
            foreach (var file in files) Overwrite(file, sameLength);
            Assert.All(before, f => Assert.NotEqual(f.Value, Sha256(f.Key)));
            Uninstall(files, keys, dir);
        })).RunAsync([job], Full, default);
        Assert.True(job.Status == JobStatus.Succeeded, job.Message);
        Assert.True(job.Backup!.Settle());

        var saved = Assert.Single(store.Load());
        Assert.Empty(saved.Missing);
        var result = store.Restore(saved);
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.All(before, f => Assert.Equal(f.Value, Sha256(f.Key)));
        if (keepsCreation) Assert.Equal(created, File.GetCreationTimeUtc(files[1]));
        Assert.Equal(created.AddDays(1), File.GetLastWriteTimeUtc(files[1]));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>卸载程序改写后留在原处的文件要换回来；之后又有改动的说明有人在用，不覆盖。</summary>
    [Fact]
    public async Task Rewritten_files_left_in_place_are_put_back_unless_changed_again()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var used = box.MakeFile(Path.Combine(dir, "used.ini"), "old");
        var before = Sha256(files[3]);
        var store = Store(box);
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => { Overwrite(files[3], true); Overwrite(used, false); Uninstall([files[1]], keys); })).RunAsync([job], Full with { AutoClean = false }, default);
        Assert.True(job.Status == JobStatus.Succeeded, job.Message);
        Assert.True(job.Backup!.Settle());
        File.WriteAllText(used, "new");
        var result = store.Restore(Assert.Single(store.Load()));
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.Equal(before, Sha256(files[3]));
        Assert.Equal("new", File.ReadAllText(used));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>卸载没有完成，文件一个没少，但设置已经被改写：备份不能当作没用而丢掉。</summary>
    [Fact]
    public async Task Cancelled_uninstall_that_rewrote_settings_keeps_the_backup()
    {
        using var box = new Sandbox();
        var (app, dir, files, _) = Install(box);
        var log = box.MakeFile(Path.Combine(dir, "run.log"), "1");
        var before = Sha256(files[3]);
        var store = Store(box);
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => File.AppendAllText(log, "2"))).RunAsync([job], Full, default);
        Assert.Null(job.Backup);
        Assert.Empty(store.Load());

        job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => Overwrite(files[3], true))).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.NeedsConfirmation, job.Status);
        Assert.True(job.Backup!.Settle());
        Assert.True(store.Restore(Assert.Single(store.Load())).Ok);
        Assert.Equal(before, Sha256(files[3]));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    [Fact]
    public async Task Nothing_is_uninstalled_when_the_disk_is_too_full()
    {
        using var box = new Sandbox();
        var (app, _, files, _) = Install(box);
        var store = new AppBackupStore(box.Layout, box.Guard, Path.Combine(box.Root, "Full"), protect: false) { RegistryRoots = [new(RegistryHive.CurrentUser, "SOFTWARE")], FreeSpace = _ => 100 << 20 };
        var runner = new Uninstaller(() => { });
        var job = new UninstallJob { App = app };
        await Engine(box, store, runner).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.Skipped, job.Status);
        Assert.Contains("空间不够", job.Message);
        Assert.Equal(0, runner.Calls);
        Assert.Empty(FileTree.Children(Path.Combine(box.Root, "Full")));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    [Fact]
    public async Task Nothing_is_uninstalled_when_a_file_is_locked()
    {
        using var box = new Sandbox();
        var (app, _, files, _) = Install(box);
        var runner = new Uninstaller(() => { });
        var job = new UninstallJob { App = app };
        using (new FileStream(files[3], FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            await Engine(box, Store(box), runner).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.Skipped, job.Status);
        Assert.Contains("正在使用", job.Message);
        Assert.Equal(0, runner.Calls);
        Assert.Empty(FileTree.Children(Path.Combine(box.Root, "Full")));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>长度不变，修改时间也改回原样。</summary>
    private static void OverwriteSecretly(string file)
    {
        var time = File.GetLastWriteTimeUtc(file);
        Overwrite(file, true);
        File.SetLastWriteTimeUtc(file, time);
        Assert.Equal(time, File.GetLastWriteTimeUtc(file));
    }

    [Fact]
    public async Task Rewrites_that_keep_length_and_time_are_noticed()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var used = box.MakeFile(Path.Combine(dir, "used.ini"), "old");
        var before = Sha256(files[3]);
        var store = Store(box);
        // 取消卸载，只有内容变了。
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => OverwriteSecretly(files[3]))).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.NeedsConfirmation, job.Status);
        Assert.True(job.Backup is not null && job.Backup.Settle(), "备份被当作没用而丢掉了");
        Assert.True(store.Restore(Assert.Single(store.Load())).Ok);
        Assert.Equal(before, Sha256(files[3]));
        store.Delete(store.Load()[0]);

        // 卸载完成后留下的文件：一个没再动过，一个又被悄悄改过。
        job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => { OverwriteSecretly(files[3]); Overwrite(used, true); Uninstall([files[1]], keys); })).RunAsync([job], Full with { AutoClean = false }, default);
        Assert.True(job.Backup!.Settle());
        var time = File.GetLastWriteTimeUtc(used);
        File.WriteAllText(used, "new");
        File.SetLastWriteTimeUtc(used, time);
        Assert.True(store.Restore(Assert.Single(store.Load())).Ok);
        Assert.Equal(before, Sha256(files[3]));
        Assert.Equal("new", File.ReadAllText(used));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>公共安装缓存里的大文件用硬链接保存，卸载期间不能被改写，但可以照常删除。</summary>
    [Fact]
    public async Task Linked_installers_cannot_be_rewritten_during_uninstall()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var gone = box.MakeFile(Path.Combine(box.Layout.Windows, "Installer", "big1.msi"), new string('a', 2 << 20));
        var other = box.MakeFile(Path.Combine(box.Layout.Windows, "Installer", "big2.msi"), new string('b', 2 << 20));
        var before = Sha256(gone);
        var store = Store(box);
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() =>
        {
            Assert.ThrowsAny<IOException>(() => Overwrite(gone, true));
            Assert.Equal(before, Sha256(gone));
            Uninstall([.. files, gone], keys, dir);
            Assert.True(RealWindowsTests.IsWine || !File.Exists(gone), "占用影响了删除"); // Wine 等解除占用后才删除
        })).RunAsync([job], Full, default);
        Assert.True(job.Status == JobStatus.Succeeded, job.Message);
        Overwrite(other, true); // 卸载结束后不再占用
        Assert.True(job.Backup!.Settle());
        var saved = Assert.Single(store.Load());
        Assert.Empty(saved.Missing);
        Assert.True(store.Restore(saved).Ok);
        Assert.Equal(before, Sha256(gone));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>1.8.1 的备份里标明已经变质的安装包不能放回去。</summary>
    [Fact]
    public void Altered_installer_in_an_old_backup_is_not_restored()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var store = Store(box);
        var running = store.Create(app, [], []);
        Uninstall(files, keys, dir);
        var saved = running.Complete() with { Missing = [files[5] + "（内容被改写）"] };
        Assert.True(store.Restore(saved).Ok);
        Assert.False(File.Exists(files[5]));
        Assert.True(File.Exists(files[1]));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    /// <summary>没能留下副本的安装包被卸载程序删掉时，要如实说明。</summary>
    [Fact]
    public void Installer_that_could_not_be_saved_is_reported()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var busy = box.MakeFile(Path.Combine(box.Layout.Windows, "Installer", "big.msi"), new string('a', 20 << 20));
        var store = Store(box);
        AppBackupStore.Running running;
        using (new FileStream(busy, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite | FileShare.Delete)) running = store.Create(app, [], []);
        Uninstall([.. files, busy], keys, dir);
        var saved = running.Complete();
        Assert.Equal(busy, Assert.Single(saved.Missing));
        store.Delete(saved);
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern bool CreateSymbolicLinkW(string link, string target, int flags);

    /// <summary>符号链接本身放回去，它指向的文件不受影响。</summary>
    [Fact]
    public async Task Symbolic_links_come_back_as_links()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var link = Path.Combine(dir, "current.exe");
        if (!CreateSymbolicLinkW(link, "主程序.exe", 0) || !File.Exists(link) || (File.GetAttributes(link) & FileAttributes.ReparsePoint) == 0) Assert.Skip("当前环境不能创建符号链接");
        var store = Store(box);
        var job = new UninstallJob { App = app };
        await Engine(box, store, new Uninstaller(() => { File.Delete(link); Uninstall(files, keys, dir); })).RunAsync([job], Full, default);
        Assert.True(job.Status == JobStatus.Succeeded, job.Message);
        Assert.True(job.Backup!.Settle());
        var result = store.Restore(Assert.Single(store.Load()));
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.True((File.GetAttributes(link) & FileAttributes.ReparsePoint) != 0);
        Assert.Equal("main", File.ReadAllText(link));
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    [Fact]
    public async Task Nothing_is_uninstalled_when_the_backup_would_be_incomplete()
    {
        using var box = new Sandbox();
        var app = box.MakeApp(box.Id + " Ghost", uninstall: @"C:\Windows\System32\cmd.exe");
        var runner = new Uninstaller(() => { });
        var job = new UninstallJob { App = app };
        var store = Store(box);
        await Engine(box, store, runner).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.Skipped, job.Status);
        Assert.Contains("不能完整备份", job.Message);
        Assert.Equal(0, runner.Calls);
        Assert.Empty(FileTree.Children(Path.Combine(box.Root, "Full")));
    }

    [Fact]
    public async Task Cancelled_uninstall_leaves_the_software_untouched_and_no_backup()
    {
        using var box = new Sandbox();
        var (app, _, files, _) = Install(box);
        var job = new UninstallJob { App = app };
        await Engine(box, Store(box), new Uninstaller(() => { })).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.NeedsConfirmation, job.Status);
        Assert.Null(job.Backup);
        Assert.Empty(FileTree.Children(Path.Combine(box.Root, "Full")));
        Assert.All(files, f => Assert.True(File.Exists(f)));
        Assert.True((File.GetAttributes(files[2]) & FileAttributes.ReadOnly) != 0, "删除备份时不能改掉原文件的属性");
        File.SetAttributes(files[2], FileAttributes.Normal);
    }

    [Fact]
    public async Task Half_finished_uninstall_keeps_the_backup_and_can_be_restored()
    {
        using var box = new Sandbox();
        var (app, _, files, keys) = Install(box);
        var store = Store(box);
        var job = new UninstallJob { App = app };
        // 删了主程序，卸载条目却还在。
        await Engine(box, store, new Uninstaller(() => Uninstall([files[1]], [keys[0]]))).RunAsync([job], Full, default);
        Assert.Equal(JobStatus.NeedsConfirmation, job.Status);
        Assert.True(job.Backup!.Settle());
        var result = store.Restore(Assert.Single(store.Load()));
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.Equal("main", File.ReadAllText(files[1]));
        Assert.True(keys[0].Exists());
        File.SetAttributes(files[2], FileAttributes.Normal);
        store.Delete(store.Load()[0]);
    }

    [Fact]
    public void Files_left_behind_are_detached_and_never_overwritten()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var store = Store(box);
        var running = store.Create(app, [], []);
        Uninstall([files[0], files[1]], [keys[2]]);
        running.Complete();
        Assert.True(running.Settle());
        // 重装的软件原地改写了留下的设置文件，备份不能跟着变。
        File.WriteAllText(files[3], "changed");
        var saved = Assert.Single(store.Load());
        Assert.Equal("{}", File.ReadAllText(Path.Combine(saved.Folder, files[3][..1].ToUpperInvariant(), files[3][3..])));
        var result = store.Restore(saved);
        Assert.True(result.Ok, string.Join("\n", result.Failed));
        Assert.Equal("changed", File.ReadAllText(files[3]));
        Assert.Equal("main", File.ReadAllText(files[1]));
        Assert.True(result.Kept > 0);
        File.SetAttributes(files[2], FileAttributes.Normal);
        store.Delete(store.Load()[0]);
    }

    [Fact]
    public void Reinstalled_software_is_not_touched_and_old_backups_expire()
    {
        using var box = new Sandbox();
        var (app, dir, files, keys) = Install(box);
        var store = Store(box);
        var running = store.Create(app, [], []);
        Uninstall(files, keys, dir);
        running.Complete();
        running.Settle();
        using (Registry.CurrentUser.CreateSubKey(app.RegistryKey!.Path)) { }
        var saved = Assert.Single(store.Load());
        Assert.NotNull(AppBackupStore.Problem(saved));
        Assert.False(store.Restore(saved).Ok);
        Assert.False(Directory.Exists(dir));

        Assert.Equal(0, store.Purge(0, DateTime.Now.AddDays(400)));
        Assert.Equal(0, store.Purge(30, DateTime.Now.AddDays(29)));
        Assert.Equal(1, store.Purge(30, DateTime.Now.AddDays(31)));
        Assert.Empty(store.Load());
    }

    /// <summary>批量卸载两个软件：各显示一行，后来手动清理的残留跟着软件一起还原，删除一个不影响另一个。</summary>
    [Fact]
    public async Task One_uninstall_is_one_entry_and_brings_back_later_cleanup()
    {
        using var box = new Sandbox();
        var store = Store(box);
        var center = new RecoveryCenter(box.Layout, box.Guard, Path.Combine(box.Root, "Backup"), new RecycleBin(() => []));
        var jobs = new List<UninstallJob>();
        var data = new List<RegistryKeyRef>();
        foreach (var id in new[] { box.Id + "One", box.Id + "Two" })
        {
            var dir = Path.Combine(box.Layout.ProgramFiles, id);
            box.MakeFile(Path.Combine(dir, "unins000.exe"), "un");
            box.MakeFile(Path.Combine(dir, id + ".exe"), id);
            data.Add(box.MakeKey(id, ("设置", id)));
            jobs.Add(new UninstallJob { App = box.MakeApp(id, dir, uninstall: $"\"{Path.Combine(dir, "unins000.exe")}\"") });
        }
        var index = 0;
        await Engine(box, store, new Uninstaller(() => Registry.CurrentUser.DeleteSubKeyTree(jobs[index++].App!.RegistryKey!.Path))).RunAsync(jobs, Full, default);
        Assert.All(jobs, j => Assert.Equal(JobStatus.Succeeded, j.Status));

        // 归属不确定、由用户在卸载后勾选清理的残留，完整备份里没有。
        var loose = box.MakeKey(box.Id + "Loose", ("", "x"));
        box.Remover().Remove([new() { Kind = LeftoverKind.RegistryKey, Path = loose.ToString(), Key = loose, AppName = jobs[0].App!.Name }]);
        Assert.False(loose.Exists(), "没有清理掉");
        jobs.ForEach(j => Assert.True(j.Backup!.Settle()));
        // 之后又清理了同名软件的残留，与这份备份无关。
        await Task.Delay(30);
        var later = box.MakeKey(box.Id + "Later", ("v", "x"));
        box.Remover().Remove([new() { Kind = LeftoverKind.RegistryKey, Path = later.ToString(), Key = later, AppName = jobs[0].App!.Name }]);

        List<RecoveryEntry> Entries() => RecoveryCenter.Combine(center.Load(), store.Load());
        RecoveryEntry Of(int job) => Entries().Single(e => e.Saved?.Name == jobs[job].App!.Name);
        Assert.Equal(3, center.Load().Count);
        Assert.Equal(3, Entries().Count);
        Assert.Equal(later.ToString(), Assert.Single(Entries().Single(e => e.Session is not null).Session!.Items).Item.Path);

        center.Delete(store, Of(1));
        Assert.Equal(2, Entries().Count);
        var result = center.RestoreApp(store, Of(0));
        Assert.True(result.Ok && result.Lost.Count == 0, string.Join("\n", result.Failed.Concat(result.Lost)));
        Assert.True(loose.Exists() && data[0].Exists() && jobs[0].App!.RegistryKey!.Exists());
        Assert.False(data[1].Exists(), "另一个软件不该回来");

        // 备份到期后，合并在里面的记录不能又单独冒出来。
        Assert.Equal(1, center.Purge(store, 30, DateTime.Now.AddDays(31)));
        Assert.Null(Assert.Single(Entries()).Saved);
    }

    [Fact]
    public void Path_gets_back_only_the_missing_folder()
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id);
        void Set(string v) { using var k = key.Open(true); k!.SetValue("Path", v, RegistryValueKind.ExpandString); }
        string Get() { using var k = key.Open(); return (string)k!.GetValue("Path", "", RegistryValueOptions.DoNotExpandEnvironmentNames); }
        static RawValue Raw(string v) => new("Path", 2, Encoding.Unicode.GetBytes(v + "\0"));
        var change = new ChangedValue(key, Raw(@"%A%\x;C:\App\bin;C:\z"), Raw(@"%A%\x;C:\z"));

        Set(@"%A%\x;C:\z");
        Assert.Empty(RegistryTree.Apply([change]));
        Assert.Equal(@"%A%\x;C:\App\bin;C:\z", Get());
        Set(@"%A%\x;C:\z;C:\New");
        RegistryTree.Apply([change]);
        Assert.Equal(@"%A%\x;C:\z;C:\New;C:\App\bin", Get());
    }

    [Fact]
    public void Temporary_registry_keys_are_not_a_restore_failure()
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id);
        var parent = key with { Path = key.Path + @"\Session" };
        using (Registry.CurrentUser.CreateSubKey(parent.Path, RegistryKeyPermissionCheck.ReadWriteSubTree, RegistryOptions.Volatile)) { }
        var normal = key with { Path = key.Path + @"\Normal" };
        Assert.Empty(RegistryTree.Apply([new SavedKey(parent with { Path = parent.Path + @"\0000" }, []), new SavedKey(normal, [])]));
        Assert.True(normal.Exists());
    }

    [Fact]
    public void Registry_file_keeps_every_byte()
    {
        using var box = new Sandbox();
        var key = new RegistryKeyRef(RegistryHive.CurrentUser, @"SOFTWARE\a [b] ""c""");
        RawValue[] values =
        [
            new("", 1, Encoding.Unicode.GetBytes("C:\\x \"y\"=z\0")), new("a\"b\\=", 1, Encoding.Unicode.GetBytes("行一\r\n行二\0")), new("odd", 1, [65, 0, 66]), new("none", 0, []),
            new("big", 4, [255, 255, 255, 255]), new("short", 4, [1]), new("q", 11, new byte[8]), new("bin", 3, [0, 10, 255]), new("@", 2, Encoding.Unicode.GetBytes("%x%\0")), new("res", 8, [1, 2]),
        ];
        var file = Path.Combine(box.Root, "r.reg");
        RegistryTree.Save(file, [new SavedKey(key, values), new SavedKey(key with { Path = key.Path + @"\空" }, [])]);
        var back = RegistryTree.Load(file);
        Assert.Equal([key, key with { Path = key.Path + @"\空" }], back.Select(k => k.Key));
        Assert.Equal(values.Select(v => (v.Name, v.Type, BitConverter.ToString(v.Data))), back[0].Values.Select(v => (v.Name, v.Type, BitConverter.ToString(v.Data))));
        File.WriteAllText(file, "[HKEY_USERS\\x]\r\n", Encoding.Unicode);
        Assert.Throws<FormatException>(() => RegistryTree.Load(file));
    }

    [Fact]
    public void Installer_product_code_is_packed() =>
        Assert.Equal("00006109C80000000100000000F01FEC", AppBackupStore.PackGuid("{90160000-008C-0000-1000-0000000FF1CE}"));

    [Fact]
    public void Restored_leftovers_can_be_cleaned_again()
    {
        using var box = new Sandbox();
        var folder = Directory.CreateDirectory(Path.Combine(box.Layout.ProgramFiles, box.Id)).FullName;
        var busy = Directory.CreateDirectory(Path.Combine(box.Layout.ProgramFiles, box.Id + "Busy")).FullName;
        var key = box.MakeKey(box.Id, ("v", "x"));
        RemovedItem Item(LeftoverItem i) => new() { Item = i, Status = RemovalStatus.Deleted, Restored = true };
        var session = new RecoverySession
        {
            Folder = Directory.CreateDirectory(Path.Combine(box.Root, "Backup", "20260102-030405-678")).FullName,
            Items = [Item(new() { Kind = LeftoverKind.Folder, Path = folder }), Item(new() { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key }), Item(new() { Kind = LeftoverKind.Folder, Path = busy })],
        };
        session.Save();
        var center = new RecoveryCenter(box.Layout, box.Guard, Path.Combine(box.Root, "Backup"), new RecycleBin(() => []));
        var problems = center.Undo(session, [box.MakeApp("Reinstalled", busy)], box.Remover());
        Assert.Contains(busy, Assert.Single(problems));
        Assert.False(Directory.Exists(folder) || key.Exists());
        Assert.True(Directory.Exists(busy));
        var left = center.Load().Single(s => s.Id == session.Id);
        Assert.Equal(busy, Assert.Single(left.Items).Item.Path);
    }
}
