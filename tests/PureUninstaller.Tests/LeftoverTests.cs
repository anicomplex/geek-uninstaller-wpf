using System.Text;
using Microsoft.Win32;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Tests;

public class LeftoverTests
{
    [Theory]
    [InlineData("7-Zip 24.08 (x64)", "7zip")] [InlineData("Foo Bar version 1.2.3", "foobar")] [InlineData("微信", "微信")]
    [InlineData("Notepad++ (64-bit x64)", "notepad++")] [InlineData("网易云音乐 v3.0.1", "网易云音乐")]
    public void Normalizes(string name, string expected) => Assert.Equal(expected, NameMatcher.Normalize(name));

    [Theory]
    [InlineData("update")] [InlineData("microsoft")] [InlineData("ab")] [InlineData("2024")] [InlineData("浏览器")] [InlineData("")]
    public void Generic_names_unusable(string name) => Assert.False(NameMatcher.IsUsable(name));

    [Fact]
    public void Finds_and_removes_everything_belonging_to_the_app()
    {
        using var box = new Sandbox();
        var name = box.Id + " Player";
        var dir = Path.Combine(box.Layout.ProgramFiles, name);
        var exe = box.MakeFile(Path.Combine(dir, "player.exe"));
        box.MakeFile(Path.Combine(box.Layout.Roaming, name, "config.ini"));
        box.MakeFile(Path.Combine(box.Layout.Local, "ZqVendor", name, "cache.bin"));
        box.MakeFile(Path.Combine(box.Layout.UserProfile, "Documents", name, "my-work.txt"));
        var link = Path.Combine(box.Layout.UserDesktop, "p.lnk");
        ShellLink.RunSta(() => { ShellLink.Create(link, exe); return 0; });
        var settings = box.MakeKey(name, ("a", 1));
        var run = new RegistryKeyRef(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
        using (var k = Registry.CurrentUser.CreateSubKey(run.Path)) k.SetValue(box.Id, $"\"{exe}\" /tray");
        var app = box.MakeApp(name + " 1.2.0", dir, "ZqVendor Ltd.");

        var items = box.Scanner.Scan(app, []);

        Assert.All(items, i => Assert.Equal(Confidence.High, i.Confidence));
        Assert.Contains(items, i => i.Path == dir);
        Assert.Contains(items, i => i.Path == Path.Combine(box.Layout.Roaming, name));
        Assert.Contains(items, i => i.Path == Path.Combine(box.Layout.Local, "ZqVendor", name));
        Assert.Contains(items, i => i.Path == link);
        Assert.Contains(items, i => i.Key == settings);
        Assert.Contains(items, i => i.Key == app.RegistryKey);
        Assert.Contains(items, i => i.Kind == LeftoverKind.RegistryValue && i.ValueName == box.Id);
        Assert.DoesNotContain(items, i => i.Path.Contains("Documents"));

        var results = box.Remover().Remove(items);
        Assert.All(results, r => Assert.Equal(RemovalStatus.Deleted, r.Status));
        Assert.False(Directory.Exists(dir));
        Assert.False(Directory.Exists(Path.Combine(box.Layout.Local, "ZqVendor")), "空的厂商目录应一并删除");
        Assert.True(File.Exists(Path.Combine(box.Layout.UserProfile, "Documents", name, "my-work.txt")));
        Assert.False(settings.Exists());
        using var after = run.Open();
        Assert.Null(after!.GetValue(box.Id));
    }

    [Fact]
    public void Folder_shared_with_another_installed_app_is_left_alone()
    {
        using var box = new Sandbox();
        var shared = Path.Combine(box.Layout.ProgramFiles, box.Id + "Suite");
        box.MakeFile(Path.Combine(shared, "Other", "other.exe"));
        var app = box.MakeApp(box.Id + "Suite", shared);
        var other = box.MakeApp(box.Id + " Other", Path.Combine(shared, "Other"));
        Assert.DoesNotContain(box.Scanner.Scan(app, [other]), i => i.Kind == LeftoverKind.Folder);
    }

    [Fact]
    public void Same_named_product_still_installed_blocks_name_matching()
    {
        using var box = new Sandbox();
        box.MakeFile(Path.Combine(box.Layout.Roaming, box.Id + "Edit", "x"));
        var app = box.MakeApp(box.Id + "Edit 1.0");
        var other = box.MakeApp(box.Id + "Edit 2.0");
        Assert.DoesNotContain(box.Scanner.Scan(app, [other]), i => i.Kind == LeftoverKind.Folder);
    }

    [Theory]
    [InlineData("Tencent")] // 厂商总目录
    [InlineData("MyStuff")] // 与程序无关的目录
    public void Mismatched_install_folder_needs_review(string folder)
    {
        using var box = new Sandbox();
        var dir = Path.Combine(folder == "Tencent" ? box.Layout.ProgramFiles : Path.Combine(box.Layout.UserProfile, "Data"), folder);
        box.MakeFile(Path.Combine(dir, "x.txt"));
        var item = Assert.Single(box.Scanner.Scan(box.MakeApp(box.Id + " Video", dir), []), i => i.Kind == LeftoverKind.Folder);
        Assert.Equal(Confidence.Low, item.Confidence);
    }

    [Fact]
    public void Install_location_pointing_at_program_files_root_is_ignored()
    {
        using var box = new Sandbox();
        var app = box.MakeApp(box.Id + " X", box.Layout.ProgramFiles);
        Assert.DoesNotContain(box.Scanner.Scan(app, []), i => i.Kind == LeftoverKind.Folder);
    }

    [Fact]
    public void Remover_refuses_protected_items_even_if_asked()
    {
        using var box = new Sandbox();
        var results = box.Remover().Remove([
            new() { Kind = LeftoverKind.Folder, Path = box.Layout.ProgramFiles },
            new() { Kind = LeftoverKind.Folder, Path = Path.Combine(box.Layout.ProgramFiles, "a", "..") },
            new() { Kind = LeftoverKind.RegistryKey, Path = "", Key = new(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft") },
            new() { Kind = LeftoverKind.ScheduledTask, Path = @"\..\..\evil" },
            new() { Kind = LeftoverKind.ScheduledTask, Path = @"\Microsoft\Windows\X" },
            new() { Kind = LeftoverKind.Service, Path = @"a\b" },
        ]);
        Assert.Equal(6, results.Count);
        Assert.All(results, r => Assert.Equal(RemovalStatus.Refused, r.Status));
        Assert.True(Directory.Exists(box.Layout.ProgramFiles));
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    [return: System.Runtime.InteropServices.MarshalAs(System.Runtime.InteropServices.UnmanagedType.U1)]
    private static extern bool CreateSymbolicLinkW(string link, string target, int flags);

    [Fact]
    public void Junction_target_survives()
    {
        using var box = new Sandbox();
        var precious = box.MakeFile(Path.Combine(box.Root, "Precious", "keep.txt"));
        var dir = Path.Combine(box.Layout.ProgramFiles, "Linky");
        box.MakeFile(Path.Combine(dir, "a.txt"));
        var link = Path.Combine(dir, "link");
        // Wine 的实现会返回成功却不创建链接，因此必须确认链接真的有效。
        if (!CreateSymbolicLinkW(link, Path.GetDirectoryName(precious)!, 1) || !File.Exists(Path.Combine(link, "keep.txt"))) Assert.Skip("当前环境不能创建符号链接");
        box.Remover().Remove([new() { Kind = LeftoverKind.Folder, Path = dir }]);
        Assert.False(Directory.Exists(dir));
        Assert.True(File.Exists(precious));
    }

    [Fact]
    public void Registry_backup_restores_every_value_kind()
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id + @"\Sub", ("text", "a\"b\\c 中文"), ("multi-line", "x\r\ny"), ("num", -5), ("bin", new byte[] { 1, 2, 255 }), ("list", new[] { "一", "two" }));
        using (var k = Registry.CurrentUser.OpenSubKey(key.Path, true)!)
        {
            k.SetValue("big", long.MaxValue, RegistryValueKind.QWord);
            k.SetValue("exp", "%PATH%\\x", RegistryValueKind.ExpandString);
            k.SetValue("", "default");
        }
        var parent = new RegistryKeyRef(RegistryHive.CurrentUser, @"SOFTWARE\" + box.Id);
        var before = RegistryBackup.Export(parent);
        var remover = box.Remover();
        Assert.Equal(RemovalStatus.Deleted, remover.Remove([new() { Kind = LeftoverKind.RegistryKey, Path = parent.ToString(), Key = parent }])[0].Status);
        Assert.False(parent.Exists());

        var file = Assert.Single(Directory.GetFiles(remover.BackupFolder!, "*.reg"));
        Assert.Equal(new byte[] { 0xFF, 0xFE }, File.ReadAllBytes(file).Take(2).ToArray());
        using (var p = System.Diagnostics.Process.Start(Path.Combine(Environment.SystemDirectory, "reg.exe"), Compat.JoinArguments("import", file))) p.WaitForExit();
        Assert.Equal(before, RegistryBackup.Export(parent));
        Registry.CurrentUser.DeleteSubKeyTree(parent.Path, false);
    }

    [Fact]
    public void Scheduled_tasks_are_read_and_microsoft_ones_skipped()
    {
        using var box = new Sandbox();
        const string xml = """<?xml version="1.0" encoding="UTF-16"?><Task xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task"><Actions><Exec><Command>"C:\Foo\up.exe"</Command></Exec></Actions></Task>""";
        Directory.CreateDirectory(Path.Combine(box.Layout.TasksFolder, "Microsoft"));
        File.WriteAllText(Path.Combine(box.Layout.TasksFolder, "FooUp"), xml, Encoding.Unicode);
        File.WriteAllText(Path.Combine(box.Layout.TasksFolder, "Microsoft", "Sys"), xml, Encoding.Unicode);
        var task = Assert.Single(PersistenceScanner.ScheduledTasks(box.Layout.TasksFolder));
        Assert.Equal((@"\FooUp", @"C:\Foo\up.exe"), (task.Name, task.Executable));
    }
}
