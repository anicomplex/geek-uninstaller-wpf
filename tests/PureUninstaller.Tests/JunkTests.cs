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

    /// <summary>不接触真实系统：进程、服务、回收站、系统清理组件和注册表都用假的。</summary>
    private static JunkCleaner Cleaner(Sandbox box, List<RunningProcess>? running = null, string[]? pending = null, Func<bool>? updating = null, Func<string, string, int>? net = null) => new(box.Layout)
    {
        Processes = () => running ?? [], PendingFiles = () => pending ?? [], UpdatePending = updating ?? (() => false),
        RecycleBin = () => (0, 0), EmptyRecycleBin = () => throw new InvalidOperationException(), Net = net ?? ((_, _) => throw new InvalidOperationException()),
        ClearRecent = () => throw new InvalidOperationException(), Measure = (_, _) => 0, Purge = (_, _, _) => throw new InvalidOperationException(), Explorer = box.MakeKey(box.Id + @"\Explorer"), Negligible = 0,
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
            .Append(box.MakeFile(Path.Combine(data, "Local State"))).Append(box.MakeFile(Path.Combine(data, "Not A Profile", "Cache", "x"))).ToList();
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
            Measure = (_, _) => 0, Explorer = box.MakeKey(box.Id + @"\Explorer"), Negligible = 0,
        };
        var groups = cleaner.Scan();
        Assert.Equal([("logs", true), ("dumps", false), ("bin", false)], groups.Select(g => (g.Id, g.Recommended)));
        Assert.Equal(1, cleaner.Clean([groups[0]]).Deleted);
        Assert.Equal((0, true, false), (emptied, File.Exists(dump), File.Exists(archived)));
        Assert.Equal((101L, 4L), cleaner.Clean([groups[1], groups[2]]) is var r ? (r.Freed, r.Deleted) : default);
        Assert.Equal((1, false), (emptied, File.Exists(dump)));
        Assert.All(new[] { other, deep, current }, f => Assert.True(File.Exists(f), f));
    }

    [Fact]
    public void Apps_with_embedded_web_pages_are_found_by_structure()
    {
        using var box = new Sandbox();
        string Make(string root, string profile, string id)
        {
            box.MakeFile(Path.Combine(root, "Local State"));
            box.MakeFile(Path.Combine(root, profile, "Preferences"));
            box.MakeFile(Path.Combine(root, profile, "Cookies"));
            box.MakeFile(Path.Combine(root, "Crashpad", "reports", "x.dmp"));
            box.MakeFile(Path.Combine(root, profile, "Code Cache", "js", id));
            return box.MakeFile(Path.Combine(root, profile, "Cache", "Cache_Data", "index"));
        }
        var (local, roaming) = (box.Layout.Local, box.Layout.Roaming);
        Make(Path.Combine(roaming, "Code"), "", "a");
        var web = Make(Path.Combine(local, "Vendor", "某软件", "EBWebView"), "Default", "b");
        Make(Path.Combine(local, "Packages", "Maker.Notes_8wekyb3d8bbwe", "LocalState", "EBWebView"), "Default", "c");
        Make(Path.Combine(local, "NewBrowser", "User Data"), "Profile 1", "d");
        // Opera 的缓存和数据分在两处
        box.MakeFile(Path.Combine(roaming, "Opera Software", "Opera Stable", "Local State"));
        box.MakeFile(Path.Combine(roaming, "Opera Software", "Opera Stable", "Default", "Preferences"));
        box.MakeFile(Path.Combine(local, "Opera Software", "Opera Stable", "Default", "Cache", "f"));
        // 只是文件夹叫 Cache 的不算
        var data = box.MakeFile(Path.Combine(roaming, "Editor", "Cache", "draft.txt"));

        var cleaner = Cleaner(box);
        var groups = cleaner.Scan();
        Assert.Equal([("Notes 缓存", "软件缓存"), ("NewBrowser 缓存", "浏览器"), ("Opera 缓存", "浏览器"), ("VS Code 缓存", "软件缓存"), ("某软件 缓存", "软件缓存")],
            groups.Select(g => (g.Title, g.Section)).OrderBy(g => g.Title, StringComparer.Ordinal).OrderBy(g => g.Title[0] is 'V' or '某' ? 1 : g.Title.StartsWith("Notes") ? -1 : 0));
        Assert.All(groups, g => Assert.True(g.Recommended && g.Blocked.Length == 0));

        // 缓存的索引文件被占用，说明软件正在运行
        using (File.Open(web, FileMode.Open, FileAccess.ReadWrite, FileShare.Read))
        {
            Assert.NotEqual("", cleaner.Scan().Single(g => g.Title.StartsWith("某软件")).Blocked);
            Assert.Single(cleaner.Clean(groups).Problems);
        }
        Assert.True(File.Exists(web));
        cleaner.Clean(cleaner.Scan());
        Assert.Empty(cleaner.Scan());
        Assert.True(File.Exists(data));
        Assert.Equal(4, Directory.GetFiles(box.Root, "Cookies", SearchOption.AllDirectories).Length);
        Assert.Equal(5, Directory.GetFiles(box.Root, "Preferences", SearchOption.AllDirectories).Length);
    }

    [Theory]
    [InlineData(@"Google\Chrome Beta\User Data", "Chrome Beta")]
    [InlineData(@"Vendor\App\EBWebView", "App")]
    [InlineData(@"MSTeams_8wekyb3d8bbwe\LocalCache\Microsoft\MSTeams\EBWebView", "MSTeams")]
    [InlineData(@"Microsoft.Windows.Search_cw5n1h2txyewy\LocalState\EBWebView", "Search")]
    [InlineData("My_App", "My_App")]
    public void Software_name_comes_from_the_folder(string folder, string expected) => Assert.Equal(expected, JunkRules.NameOf(folder));

    [Fact]
    public void Windows_components_measure_and_purge()
    {
        using var box = new Sandbox();
        var updating = false;
        var purged = new List<string>();
        // 缩略图有一部分正在使用，清理后还剩 1000 字节
        long Left(string key, long size) => purged.Contains(key) ? 1000 : size;
        var cleaner = new JunkCleaner(box.Layout)
        {
            Processes = () => [], PendingFiles = () => [], UpdatePending = () => updating, RecycleBin = () => (0, 0), Explorer = box.MakeKey(box.Id + @"\Explorer"),
            Measure = (key, _) => key switch { "Thumbnail Cache" => Left(key, 5_000_000), "Update Cleanup" => Left(key, 3_000_000_000), "Windows Defender" => 10, "Previous Installations" => 9_000_000, _ => 0 },
            Purge = (key, _, _) => { purged.Add(key); return key switch { "Thumbnail Cache" => 5_000_000, "Update Cleanup" => 3_000_000_000, _ => -1 }; },
        };
        var groups = cleaner.Scan();
        // 小得不值得清理的不列出
        Assert.Equal([("缩略图缓存", true), ("已被取代的系统更新", false), ("以前的 Windows 安装（Windows.old）", false)], groups.Select(g => (g.Title, g.Recommended)));
        var result = cleaner.Clean(groups);
        Assert.Equal((3_004_998_000L, 1), (result.Freed, result.Problems.Count));
        Assert.Equal(3, purged.Count);

        updating = true;
        Assert.Equal(2, cleaner.Clean(groups).Problems.Count);
        Assert.Equal("Thumbnail Cache", purged.Last());
    }

    [Fact]
    public void Shortcuts_and_traces()
    {
        using var box = new Sandbox();
        string Link(string folder, string name, string target)
        {
            Directory.CreateDirectory(folder);
            var path = Path.Combine(folder, name + ".lnk");
            ShellLink.RunSta(() => { ShellLink.Create(path, target); return 0; });
            return path;
        }
        var gone = Link(box.Layout.UserDesktop, "已卸载", Path.Combine(box.Layout.ProgramFiles, "Gone", "gone.exe"));
        var good = Link(box.Layout.UserDesktop, "正常", box.MakeFile(Path.Combine(box.Layout.ProgramFiles, "Good", "good.exe")));
        var usb = Link(Path.Combine(box.Layout.CommonStartMenu, "Programs"), "移动硬盘", @"Q:\Tools\tool.exe");
        var system = Link(box.Layout.CommonDesktop, "系统", Path.Combine(box.Layout.Windows, "missing.exe"));
        var recent = Link(Path.Combine(box.Layout.Roaming, "Microsoft", "Windows", "Recent"), "文档", @"C:\x.txt");
        var explorer = box.MakeKey(box.Id + @"\Explorer");
        box.MakeKey(box.Id + @"\Explorer\RunMRU", ("a", @"cmd\1"), ("MRUList", "a"));
        box.MakeKey(box.Id + @"\Explorer\TypedPaths", ("url1", @"C:\"));
        var cleared = 0;
        var cleaner = new JunkCleaner(box.Layout)
        {
            Processes = () => [], PendingFiles = () => [], RecycleBin = () => (0, 0), Measure = (_, _) => 0, Explorer = explorer, ClearRecent = () => cleared++,
        };
        var groups = cleaner.Scan();
        Assert.Equal([("shortcuts", 1L), ("recent", 1L), ("typed", 2L)], groups.Select(g => (g.Id, g.Count)));
        Assert.All(groups, g => Assert.False(g.Recommended));
        Assert.Contains("gone.exe", Assert.Single(groups[0].Contents));
        cleaner.Clean(groups);
        Assert.False(File.Exists(gone));
        Assert.All(new[] { good, usb, system, recent }, f => Assert.True(File.Exists(f), f));
        Assert.Equal(1, cleared);
        Assert.DoesNotContain(cleaner.Scan(), g => g.Id is "typed" or "shortcuts");
    }

    [Fact]
    public void Old_drivers_logs_and_read_only_caches()
    {
        using var box = new Sandbox();
        var driver = Old(box, Path.Combine(box.Root, "NVIDIA", "DisplayDriver", "setup.exe"));
        Age(Path.GetDirectoryName(driver)!);
        var log = Old(box, Path.Combine(box.Layout.Roaming, "Tencent", "WeChat", "Log", "a.xlog"));
        var today = box.MakeFile(Path.Combine(box.Layout.Roaming, "Tencent", "WeChat", "Log", "b.xlog"));
        var locked = box.MakeFile(Path.Combine(box.Layout.Local, "npm-cache", "_cacache", "content", "x"));
        File.SetAttributes(locked, FileAttributes.ReadOnly);
        var cleaner = Cleaner(box);
        var groups = cleaner.Scan();
        Assert.Equal([("drivers", false), ("app-logs", true), ("dev-npm", false)], groups.Select(g => (g.Id, g.Recommended)));
        cleaner.Clean(groups);
        Assert.False(Directory.Exists(Path.GetDirectoryName(driver)) || File.Exists(log));
        Assert.True(File.Exists(today));
        // Wine 没有实现删除只读文件的新接口
        if (!RealWindowsTests.IsWine) Assert.False(File.Exists(locked));
        else File.SetAttributes(locked, FileAttributes.Normal);
    }

    [Fact]
    public void Scan_and_clean_can_be_stopped()
    {
        using var box = new Sandbox();
        var file = Old(box, Path.Combine(box.Layout.Local, "Temp", "a.tmp"));
        var cleaner = Cleaner(box);
        var groups = cleaner.Scan();
        var stopped = new CancellationToken(true);
        Assert.Throws<OperationCanceledException>(() => cleaner.Scan(ct: stopped));
        Assert.Single(cleaner.Clean(groups, ct: stopped).Problems);
        Assert.True(File.Exists(file));
    }
}
