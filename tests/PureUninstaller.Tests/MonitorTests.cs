using Microsoft.Win32;

namespace PureUninstaller.Tests;

public class MonitorTests
{
    private static InstallSnapshot Take(Sandbox box, IReadOnlyList<InstalledApp> apps, InstallSnapshot? before = null) =>
        InstallSnapshot.Take(box.Layout, box.Guard, () => apps, [Path.Combine(box.Layout.UserProfile, "D")], before);

    [Fact]
    public void Install_is_recorded_and_noise_is_marked_uncertain()
    {
        using var box = new Sandbox();
        var pf = box.Layout.ProgramFiles;
        var other = box.MakeApp("Other" + box.Id, Path.Combine(pf, "Other"));
        box.MakeFile(Path.Combine(pf, "Other", "old.exe"));
        box.MakeFile(Path.Combine(box.Layout.UserProfile, "D", "Games", "x.txt"));
        var before = Take(box, [other]);
        Assert.Empty(before.NewFolders);

        // —— 安装 ——
        var dir = Path.Combine(pf, "Strange");
        var exe = box.MakeFile(Path.Combine(dir, "main.exe"), "12345");
        var app = box.MakeApp(box.Id, dir, "Acme" + box.Id);
        box.MakeFile(Path.Combine(box.Layout.Roaming, box.Id, "cfg.ini"));
        box.MakeFile(Path.Combine(box.Layout.Local, "SomeoneElse", "cache"));       // 别的程序
        box.MakeFile(Path.Combine(pf, "Other", "new.dll"));                          // 别的程序更新
        box.MakeFile(Path.Combine(box.Layout.UserProfile, "D", "Games", "Fresh", "a.bin"));
        box.MakeFile(Path.Combine(box.Layout.Windows, "System32", "drv.dll"));
        box.MakeFile(Path.Combine(box.Layout.UserProfile, "." + box.Id, "x"));
        box.MakeFile(Path.Combine(box.Layout.Local, "Microsoft", "Edge", "tmp"));   // 受保护，不记录
        var link = Path.Combine(box.Layout.UserDesktop, "s.lnk");
        ShellLink.RunSta(() => { ShellLink.Create(link, exe); return 0; });
        var key = box.MakeKey(box.Id, ("a", "b"));
        var stray = box.MakeKey("Stray" + box.Id, ("a", "b"));

        var record = InstallMonitor.Analyze(before, Take(box, [other, app], before), "", box.Layout, box.Guard);
        Assert.Equal(app.Name, record.Name);
        Assert.Equal([app.Id], record.AppIds);
        Confidence? Of(string path) => record.Items.FirstOrDefault(i => i.Path.Equals(path, StringComparison.OrdinalIgnoreCase))?.Confidence;
        Assert.Equal(Confidence.High, Of(dir));
        Assert.Equal(Confidence.High, Of(link));
        Assert.Equal(Confidence.High, Of(Path.Combine(box.Layout.Roaming, box.Id)));
        Assert.Equal(Confidence.High, Of(key.ToString()));
        Assert.Equal(Confidence.High, Of(Path.Combine(box.Layout.UserProfile, "." + box.Id)));
        Assert.Equal(Confidence.Low, Of(stray.ToString()));
        Assert.Equal(Confidence.Low, Of(Path.Combine(box.Layout.Local, "SomeoneElse")));
        Assert.Equal(Confidence.Low, Of(Path.Combine(pf, "Other", "new.dll")));
        Assert.Equal(Confidence.Low, Of(Path.Combine(box.Layout.UserProfile, "D", "Games", "Fresh")));
        Assert.DoesNotContain(record.Items, i => i.Path.Contains("Edge"));
        Assert.DoesNotContain(record.Items, i => i.Path.Contains("drv.dll"));
        Assert.Contains(record.Notes, n => n.Contains("drv.dll"));
        Assert.Equal(5, record.Items.First(i => i.Path == dir).SizeBytes);

        // 存取后不变
        var store = new InstallRecordStore(Path.Combine(box.Root, "Monitor"));
        store.Save(record);
        var back = Assert.Single(store.Load());
        Assert.Equal(record.Items, back.Items);
        Assert.Equal((record.Id, record.Name, record.AppIds.Single(), record.Notes.Count), (back.Id, back.Name, back.AppIds.Single(), back.Notes.Count));

        // 卸载时：别的程序目录里的文件不再列出，已消失的也不列出
        Directory.Delete(dir, true);
        var left = store.ItemsFor(app, [other], box.Layout, box.Guard).ToList();
        Assert.DoesNotContain(left, i => i.Path == dir || i.Path.Contains("new.dll"));
        Assert.Contains(left, i => i.Path == link);
        Assert.Empty(store.ItemsFor(other, [app], box.Layout, box.Guard));

        store.Delete(back);
        Assert.Empty(store.Load());
    }

    [Fact]
    public void Vendor_folder_is_recorded_per_product_and_later_installs_are_protected()
    {
        using var box = new Sandbox();
        var before = Take(box, []);
        var vendor = Path.Combine(box.Layout.ProgramFiles, "Tencent");
        var dir = Path.Combine(vendor, box.Id);
        box.MakeFile(Path.Combine(dir, "a.exe"));
        var app = box.MakeApp(box.Id, dir);
        var record = InstallMonitor.Analyze(before, Take(box, [app], before), "", box.Layout, box.Guard);
        Assert.DoesNotContain(record.Items, i => PathUtil.Same(i.Path, vendor));
        Assert.Contains(record.Items, i => i.Path == dir && i.Confidence == Confidence.High);

        // 之后另一个程序装进了同一个目录：整个目录不能再删。
        var later = box.MakeApp("Later" + box.Id, Path.Combine(dir, "Plugin"));
        Assert.DoesNotContain(InstallMonitor.Remaining(record, [later], box.Layout, box.Guard, app), i => i.Path == dir);
    }

    [Fact]
    public async Task Uninstall_uses_the_record_to_find_differently_named_data()
    {
        using var box = new Sandbox();
        var before = Take(box, []);
        var dir = Path.Combine(box.Layout.ProgramFiles, box.Id);
        box.MakeFile(Path.Combine(dir, "a.exe"));
        var odd = Path.Combine(box.Layout.ProgramFiles, "Unrelated Name");          // 只有监控才能发现
        box.MakeFile(Path.Combine(odd, "b.dll"));
        var app = box.MakeApp(box.Id, dir);
        var store = new InstallRecordStore(Path.Combine(box.Root, "Monitor"));
        store.Save(InstallMonitor.Analyze(before, Take(box, [app], before), "", box.Layout, box.Guard));
        Assert.DoesNotContain(box.Scanner.Scan(app, []), i => i.Path == odd);

        var engine = new UninstallEngine(box.Layout, box.Guard, new UninstallRunner(), () => [])
        {
            BackupRoot = Path.Combine(box.Root, "Backup"),
            RecordedItems = (a, installed) => store.ItemsFor(a, installed, box.Layout, box.Guard),
        };
        var job = new UninstallJob { App = app };
        await engine.RunAsync([job], new UninstallOptions { ForceOnly = true, AutoClean = true, UseRecycleBin = false }, CancellationToken.None);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.False(Directory.Exists(odd));
        Assert.False(Directory.Exists(dir));
    }

    [Fact]
    public void Tampered_record_cannot_reach_protected_places()
    {
        using var box = new Sandbox();
        var precious = box.MakeFile(Path.Combine(box.Layout.Windows, "System32", "keep.dll"));
        var record = new InstallRecord
        {
            Id = "x", Name = box.Id,
            Items =
            [
                new() { Kind = LeftoverKind.File, Path = precious, Confidence = Confidence.High },
                new() { Kind = LeftoverKind.Folder, Path = box.Layout.ProgramFiles, Confidence = Confidence.High },
                new() { Kind = LeftoverKind.Folder, Path = box.Layout.Windows + @"\..\Windows", Confidence = Confidence.High },
                new() { Kind = LeftoverKind.RegistryKey, Path = "k", Key = new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft"), Confidence = Confidence.High },
            ],
        };
        Assert.Empty(InstallMonitor.Remaining(record, [], box.Layout, box.Guard));
        File.WriteAllText(Path.Combine(box.Root, "bad.json"), "{ nope");
        Assert.Empty(new InstallRecordStore(box.Root).Load());
    }
}
