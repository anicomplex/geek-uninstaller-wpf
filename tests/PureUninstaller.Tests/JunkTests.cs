namespace PureUninstaller.Tests;

public class JunkTests
{
    private static readonly DateTime Past = DateTime.Now.AddDays(-30);

    private static string Old(Sandbox box, string path, string content = "12345")
    {
        box.MakeFile(path, content);
        Age(path);
        return path;
    }

    /// <summary>把文件或文件夹改成 30 天前。文件夹要在放好内容之后再改。</summary>
    private static void Age(string path)
    {
        if (Directory.Exists(path)) { Directory.SetCreationTime(path, Past); Directory.SetLastWriteTime(path, Past); }
        else { File.SetCreationTime(path, Past); File.SetLastWriteTime(path, Past); }
    }

    private static JunkCleaner Cleaner(Sandbox box, List<RunningProcess>? running = null, string[]? pending = null, Func<bool>? updating = null, Func<string, string, int>? net = null) => new(box.Layout)
    {
        Processes = () => running ?? [], PendingFiles = () => pending ?? [], UpdatePending = updating ?? (() => false),
        RecycleBin = () => (0, 0), EmptyRecycleBin = () => throw new InvalidOperationException(), Net = net ?? ((_, _) => throw new InvalidOperationException()),
    };

    [Fact]
    public void Only_untouched_temporary_items_are_removed()
    {
        using var box = new Sandbox();
        string T(params string[] parts) => Path.Combine([box.Layout.Local, "Temp", .. parts]);
        var stale = Old(box, T("stale.tmp"));
        var nested = Old(box, T("setup", "a", "b.dat"));
        Age(T("setup", "a")); Age(T("setup"));
        // 整个文件夹里只要有一项是新的就全部保留
        var mixed = Old(box, T("mixed", "old.dat"));
        box.MakeFile(T("mixed", "new.dat")); Age(T("mixed"));
        // 修改时间很早，但是刚刚解压出来的
        var extracted = box.MakeFile(T("extracted.dll")); File.SetLastWriteTime(extracted, Past);
        // Wine 不单独保存创建时间
        if (RealWindowsTests.IsWine) File.SetLastWriteTime(extracted, DateTime.Now);
        var running = Old(box, T("portable", "data.bin")); Age(T("portable"));
        var pending = Old(box, T("pending", "x.dll")); Age(T("pending"));
        var document = Old(box, Path.Combine(box.Layout.UserProfile, "Documents", "old.tmp"));

        var cleaner = Cleaner(box, [new(1, "app.exe", T("portable", "app.exe"))], [pending]);
        var group = Assert.Single(cleaner.Scan());
        Assert.Equal(("temp-user", 2L, 10L, true), (group.Id, group.Count, group.Size, group.Recommended));
        var result = cleaner.Clean([group]);
        Assert.Equal((10L, 2L, 0L), (result.Freed, result.Deleted, result.Skipped));
        Assert.False(File.Exists(stale) || Directory.Exists(T("setup")) || File.Exists(nested));
        Assert.All(new[] { mixed, extracted, running, pending, document, T("mixed", "new.dat") }, f => Assert.True(File.Exists(f), f));
        Assert.True(Directory.Exists(T()));
    }

    [Fact]
    public void Used_and_changed_files_are_skipped()
    {
        using var box = new Sandbox();
        var temp = Path.Combine(box.Layout.Windows, "Temp");
        var used = Old(box, Path.Combine(temp, "used.log"));
        var changed = Old(box, Path.Combine(temp, "changed.log"));
        var gone = Old(box, Path.Combine(temp, "gone.log"));
        var cleaner = Cleaner(box);
        var group = Assert.Single(cleaner.Scan());
        File.WriteAllText(changed, "扫描之后写入的内容");
        File.Delete(gone);
        using (File.Open(used, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete))
        {
            var result = cleaner.Clean([group]);
            Assert.Equal((0L, 0L, 2L), (result.Freed, result.Deleted, result.Skipped));
        }
        Assert.True(File.Exists(used) && File.Exists(changed));
    }

    [Fact]
    public void Folder_swapped_for_a_link_does_not_redirect_the_deletion()
    {
        using var box = new Sandbox();
        var temp = Path.Combine(box.Layout.Local, "Temp");
        var folder = Path.Combine(temp, "swap");
        Old(box, Path.Combine(folder, "a.txt")); Age(folder);
        var target = Path.Combine(box.Root, "Target");
        var victim = Old(box, Path.Combine(target, "a.txt"));
        var cleaner = Cleaner(box);
        var group = Assert.Single(cleaner.Scan());

        Directory.Delete(folder, true);
        MakeLink(folder, target);
        var result = cleaner.Clean([group]);
        Assert.Equal((0L, 1L), (result.Deleted, result.Skipped));
        Assert.True(File.Exists(victim));

        // 重新扫描时不进入链接；根目录本身是链接时整个不处理
        Assert.Empty(cleaner.Scan());
        Directory.Delete(folder);
        Directory.Delete(temp);
        MakeLink(temp, target);
        Assert.Empty(cleaner.Scan());
        Directory.Delete(temp);
    }

    private static void MakeLink(string link, string target)
    {
        SystemTool.Run("cmd.exe", "/c", "mklink", "/J", link, target);
        Assert.SkipUnless(Directory.Exists(link) && FileTree.IsLink(new DirectoryInfo(link)), "无法创建目录联接");
    }

    [Fact]
    public void Browser_cache_is_removed_only_when_the_browser_is_closed()
    {
        using var box = new Sandbox();
        var data = Path.Combine(box.Layout.Local, "Google", "Chrome", "User Data");
        var keep = new[] { "Preferences", "History", "Login Data", @"Network\Cookies", @"Local Storage\x" }.Select(n => box.MakeFile(Path.Combine(data, "Default", n)))
            .Append(box.MakeFile(Path.Combine(data, "Not A Profile", "Cache", "x"))).ToList();
        var cache = box.MakeFile(Path.Combine(data, "Default", "Cache", "Cache_Data", "f_1"));
        var running = new List<RunningProcess> { new(1, "CHROME.EXE", @"C:\x\chrome.exe") };
        var cleaner = Cleaner(box, running);
        var blocked = Assert.Single(cleaner.Scan());
        Assert.NotEqual("", blocked.Blocked);
        Assert.Single(cleaner.Clean([blocked]).Problems);
        Assert.True(File.Exists(cache));

        running.Clear();
        var group = Assert.Single(cleaner.Scan());
        Assert.Equal(("", 1L), (group.Blocked, group.Count));
        Assert.Equal(1, cleaner.Clean([group]).Deleted);
        Assert.False(File.Exists(cache));
        Assert.All(keep, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public void Update_downloads_need_a_stopped_service_and_no_pending_update()
    {
        using var box = new Sandbox();
        var root = Path.Combine(box.Layout.Windows, "SoftwareDistribution");
        var file = box.MakeFile(Path.Combine(root, "Download", "abc", "x.cab"));
        var store = box.MakeFile(Path.Combine(root, "DataStore", "DataStore.edb"));
        var (updating, stop) = (true, -1);
        var calls = new List<string>();
        var cleaner = Cleaner(box, updating: () => updating, net: (verb, service) => { calls.Add(verb + " " + service); return verb == "stop" ? stop : 0; });

        var group = Assert.Single(cleaner.Scan());
        Assert.False(group.Recommended);
        Assert.NotEqual("", group.Blocked);
        Assert.Single(cleaner.Clean([group]).Problems);
        Assert.Empty(calls);

        updating = false;
        Assert.Single(cleaner.Clean([group]).Problems);
        Assert.True(File.Exists(file));
        Assert.Equal(["stop wuauserv", "start wuauserv"], calls);

        stop = 0;
        Assert.Equal(1, cleaner.Clean([group]).Deleted);
        Assert.False(Directory.Exists(Path.Combine(root, "Download", "abc")));
        Assert.True(File.Exists(store));
        Assert.Equal(4, calls.Count);

        // 服务本来没有运行，清理后不去启动它
        stop = 2;
        box.MakeFile(file);
        cleaner.Clean(cleaner.Scan());
        Assert.Equal(["stop wuauserv"], calls.Skip(4));
    }

    [Fact]
    public void Dumps_logs_and_recycle_bin()
    {
        using var box = new Sandbox();
        var windows = box.Layout.Windows;
        var dump = box.MakeFile(Path.Combine(windows, "MEMORY.DMP"));
        var other = box.MakeFile(Path.Combine(windows, "win.ini"));
        var deep = Old(box, Path.Combine(windows, "System32", "MEMORY.DMP"));
        var archived = Old(box, Path.Combine(windows, "Logs", "CBS", "CbsPersist_1.cab"));
        var current = Old(box, Path.Combine(windows, "Logs", "CBS", "CBS.log"));
        var emptied = 0;
        var cleaner = new JunkCleaner(box.Layout)
        {
            Processes = () => [], PendingFiles = () => [], UpdatePending = () => false, RecycleBin = () => (100, 3), EmptyRecycleBin = () => { emptied++; return true; },
        };
        var groups = cleaner.Scan();
        Assert.Equal([("logs", true), ("dumps", false), ("bin", false)], groups.Select(g => (g.Id, g.Recommended)));
        Assert.Equal(1, cleaner.Clean([groups[0]]).Deleted);
        Assert.Equal((0, true, false), (emptied, File.Exists(dump), File.Exists(archived)));
        Assert.Equal((101L, 4L), cleaner.Clean([groups[1], groups[2]]) is var r ? (r.Freed, r.Deleted) : default);
        Assert.Equal((1, false), (emptied, File.Exists(dump)));
        Assert.All(new[] { other, deep, current }, f => Assert.True(File.Exists(f), f));
    }
}
