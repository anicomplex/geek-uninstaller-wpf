namespace PureUninstaller.Core.Services;

/// <summary>要清理的一个文件夹。</summary>
/// <param name="ByItem">把根目录下的每一项当作整体，里面有任何较新的内容或正在运行的程序就整个保留。</param>
internal sealed record JunkRoot(string Path, Func<string, bool>? Name = null, bool Deep = true, TimeSpan Age = default, bool ByItem = false, bool RemoveFolders = false);

/// <param name="Check">返回现在不能清理的原因，为空表示可以清理。扫描时和删除前各检查一次。</param>
internal sealed record JunkRule(string Id, string Section, string Title, string Detail, bool Recommended, IReadOnlyList<JunkRoot> Roots, Func<string>? Check = null);

/// <summary>垃圾所在的位置。只写确定可以重新生成的内容；用户文档、聊天记录、登录信息都不在内。</summary>
internal sealed class JunkRules(SystemLayout layout, Func<string, bool> isRunning, Func<bool> updatePending)
{
    public const string System = "系统", Browsers = "浏览器", Apps = "软件缓存", Developer = "开发工具", Traces = "使用痕迹";
    public static readonly string[] Sections = [System, Browsers, Apps, Developer, Traces];

    /// <summary>与 Windows 磁盘清理一致：临时文件 7 天没有改动才算垃圾。</summary>
    private static readonly TimeSpan Week = TimeSpan.FromDays(7);

    /// <summary>由 Windows 自带的磁盘清理组件处理的项目。Key 是 VolumeCaches 下的名称。</summary>
    public static readonly (string Key, string Title, string Detail, bool Recommended, bool IsUpdate)[] Handlers =
    [
        ("Thumbnail Cache", "缩略图缓存", "图片、视频和文档的预览图，浏览文件夹时会自动重建。", true, false),
        ("Internet Cache Files", "系统网页组件缓存", "Windows 和一些软件内嵌网页留下的缓存。", true, false),
        ("Delivery Optimization Files", "传递优化文件", "用来向其他电脑分享更新的下载缓存。", true, false),
        ("Windows Defender", "Microsoft Defender 旧文件", "Defender 不再需要的文件，不影响防护。", true, false),
        ("Temporary Setup Files", "Windows 安装临时文件", "安装程序用过、已经不需要的文件。", true, false),
        ("Feedback Hub Archive log files", "反馈中心日志", "反馈中心留下的旧日志。", true, false),
        ("Diagnostic Data Viewer database files", "诊断数据查看器数据库", "用“诊断数据查看器”才会用到。", true, false),
        ("Windows Upgrade Log Files", "Windows 升级日志", "升级失败时排查问题用。", false, false),
        ("Device Driver Packages", "旧版设备驱动", "已经被新版本取代的驱动。清理后，设备管理器里不能再回退到旧驱动。", false, false),
        ("Update Cleanup", "已被取代的系统更新", "往往能腾出较多空间，但可能需要十几分钟。清理后不能再卸载已经安装的更新。", false, true),
        ("Previous Installations", "以前的 Windows 安装（Windows.old）", "清理后不能再退回之前的 Windows 版本，里面残留的旧文件也会一起删除。", false, true),
    ];

    private string W(string p) => Path.Combine(layout.Windows, p);
    private string L(string p) => Path.Combine(layout.Local, p);
    private string R(string p) => Path.Combine(layout.Roaming, p);
    private string Low(string p) => Path.Combine(layout.LocalLow, p);
    private string Home(string p) => Path.Combine(layout.UserProfile, p);

    private static JunkRoot Temp(string path) => new(path, Age: Week, ByItem: true, RemoveFolders: true);
    private static JunkRoot Cache(string path) => new(path);
    private static JunkRoot Logs(string path, string extension = "") => new(path, n => n.EndsWith(extension, StringComparison.OrdinalIgnoreCase), Age: Week);
    private static bool HasPrefix(string name, string prefix) => name.StartsWith(prefix, StringComparison.OrdinalIgnoreCase);
    private static IEnumerable<DirectoryInfo> Folders(string path) => FileTree.Directories(path).Where(d => !FileTree.IsLink(d));

    private Func<string> Closed(params string[] processes) => () => processes.Any(isRunning) ? "程序正在运行（可能在后台），完全退出后重新扫描" : "";
    public string CheckUpdate() => isRunning("TiWorker.exe") || updatePending() ? "有更新正在安装或等待重启，完成后再清理" : "";

    public IEnumerable<JunkRule> All() => SystemRules().Concat(ChromiumRules()).Concat(AppRules()).Concat(DeveloperRules());

    private IEnumerable<JunkRule> SystemRules()
    {
        static bool Dump(string name) => name.EndsWith(".dmp", StringComparison.OrdinalIgnoreCase);
        string[] reports = ["ReportArchive", "ReportQueue", "Temp"];

        yield return new("temp-user", System, "用户临时文件", "软件和安装包留下的临时文件，只清理 7 天内没有改动过的。", true, [Temp(L("Temp"))]);
        yield return new("temp-windows", System, "Windows 临时文件", "系统和服务留下的临时文件，只清理 7 天内没有改动过的。", true, [Temp(W("Temp"))]);
        yield return new("temp-store", System, "商店应用临时文件", "商店应用自己的临时文件和网页缓存，不包括应用数据。", true,
            Folders(L("Packages")).SelectMany(p => new[] { Temp(Path.Combine(p.FullName, "TempState")), Temp(Path.Combine(p.FullName, @"AC\Temp")), Cache(Path.Combine(p.FullName, @"AC\INetCache")) }).ToList());
        yield return new("reports", System, "错误报告", "程序出错时 Windows 生成的报告。", true,
            reports.SelectMany(r => new[] { Path.Combine(layout.ProgramData, @"Microsoft\Windows\WER", r), L($@"Microsoft\Windows\WER\{r}") }).Select(p => new JunkRoot(p, RemoveFolders: true)).ToList());
        yield return new("logs", System, "Windows 旧日志", "更新和系统维护留下的日志，7 天以前的。", true,
        [
            new(W(@"Logs\CBS"), n => HasPrefix(n, "CbsPersist_"), Deep: false, Age: Week), Logs(W(@"Logs\WindowsUpdate"), ".etl"), Logs(W(@"Logs\SIH"), ".etl"), Logs(W(@"Logs\waasmedic"), ".etl"),
            Logs(W(@"Logs\MoSetup"), ".log"), Logs(Path.Combine(layout.ProgramData, @"USOShared\Logs"), ".etl"),
        ]);
        yield return new("shader", System, "显卡着色器缓存", "删除后会自动重建，但游戏第一次启动会变慢或短暂卡顿。", false,
            new[] { L("D3DSCache"), L(@"NVIDIA\DXCache"), L(@"NVIDIA\GLCache"), Low(@"NVIDIA\PerDriverVersion\DXCache"), L(@"AMD\DxCache"), L(@"AMD\DxcCache"), L(@"AMD\GLCache"), Low(@"Intel\ShaderCache") }.Select(Cache).ToList());
        var drive = Path.GetDirectoryName(layout.Windows)!;
        yield return new("drivers", System, "显卡驱动安装包", "安装显卡驱动时解压在系统盘根目录的 AMD、NVIDIA 文件夹，装好以后就用不到了。", false, [Temp(Path.Combine(drive, "AMD")), Temp(Path.Combine(drive, "NVIDIA"))]);
        yield return new("dumps", System, "崩溃和蓝屏转储", "排查蓝屏、程序崩溃时要用，没有这类问题可以清理。", false,
            [new(L("CrashDumps"), Dump), new(W("Minidump"), Dump), new(W("LiveKernelReports"), Dump), new(layout.Windows, n => n.Equals("MEMORY.DMP", StringComparison.OrdinalIgnoreCase), Deep: false)]);
        yield return new("update", System, "Windows 更新下载文件", "更新安装后留下的下载文件。还没装完的更新需要重新下载。清理时会暂停 Windows 更新服务。", false,
            [new(W(@"SoftwareDistribution\Download"), RemoveFolders: true)], CheckUpdate);
    }

    // ---- Chromium 内核的浏览器和软件 ----

    /// <summary>已知的数据目录（相对于 Local 或 Roaming）。没列出的按文件夹名显示。</summary>
    private static readonly (string Folder, string Name, string Process, bool IsBrowser)[] Known =
    [
        (@"Google\Chrome\User Data", "Chrome", "chrome.exe", true), (@"Microsoft\Edge\User Data", "Edge", "msedge.exe", true), (@"BraveSoftware\Brave-Browser\User Data", "Brave", "brave.exe", true),
        (@"Vivaldi\User Data", "Vivaldi", "vivaldi.exe", true), (@"Tencent\QQBrowser\User Data", "QQ 浏览器", "QQBrowser.exe", true), (@"360Chrome\Chrome\User Data", "360 极速浏览器", "360chrome.exe", true),
        (@"360se6\User Data", "360 安全浏览器", "360se.exe", true), (@"Opera Software\Opera Stable", "Opera", "opera.exe", true), (@"Opera Software\Opera GX Stable", "Opera GX", "opera.exe", true),
        ("Code", "VS Code", "Code.exe", false), ("discord", "Discord", "Discord.exe", false), (@"Microsoft\Teams", "Teams（旧版）", "Teams.exe", false), ("LarkShell", "飞书", "Feishu.exe", false),
    ];

    private static readonly string[] ProfileCaches = ["Cache", "Code Cache", "GPUCache", "DawnCache", "DawnGraphiteCache", "DawnWebGPUCache"];
    private static readonly string[] SharedCaches = ["ShaderCache", "GrShaderCache", "GraphiteDawnCache", "component_crx_cache", "extensions_crx_cache", @"Crashpad\reports", "CachedData", "CachedExtensionVSIXs"];

    /// <summary>
    /// 很多软件（Electron、WebView2、CEF）和浏览器用同一种目录结构：根目录有 Local State，配置目录有 Preferences。
    /// 按结构识别，不用逐个登记软件；只取其中的缓存文件夹，登录状态和数据都不动。
    /// </summary>
    private IEnumerable<JunkRule> ChromiumRules()
    {
        var found = new[] { layout.Local, layout.Roaming }.SelectMany(root => FindChromium(root, 3).Select(f => (Root: root, Folder: f)))
            .Concat(Folders(L("Packages")).SelectMany(p => FindChromium(Path.Combine(p.FullName, "LocalState"), 1).Concat(FindChromium(Path.Combine(p.FullName, "LocalCache"), 4)).Select(f => (Root: L("Packages"), Folder: f))));
        foreach (var (root, folder) in found.ToList())
        {
            var relative = folder.Substring(root.Length + 1);
            var known = Known.FirstOrDefault(k => PathUtil.Same(k.Folder, relative));
            // Opera 把数据放在 Roaming，缓存放在 Local 的同名目录
            var bases = new[] { folder, L(relative) }.Distinct(StringComparer.OrdinalIgnoreCase).ToList();
            var profiles = new[] { "" }.Concat(Folders(folder).Select(d => d.Name)).Where(p => File.Exists(Path.Combine(folder, p, "Preferences"))).ToList();
            var caches = bases.SelectMany(b => profiles.SelectMany(p => ProfileCaches.Select(c => Path.Combine(b, p, c))).Concat(SharedCaches.Select(c => Path.Combine(b, c)))).ToList();
            var locks = caches.SelectMany(c => new[] { Path.Combine(c, "index"), Path.Combine(c, "Cache_Data", "index") }).Prepend(Path.Combine(folder, "lockfile")).ToList();
            var isBrowser = known.IsBrowser || PathUtil.Same(Compat.FileName(folder), "User Data");
            yield return new("chromium-" + relative, isBrowser ? Browsers : Apps, (known.Name ?? NameOf(relative)) + " 缓存",
                isBrowser ? "网页图片、脚本等缓存。不影响登录状态、密码、历史记录和书签，之后第一次打开网页会慢一点。" : "软件内置网页的缓存，会自动重建，不影响登录状态和数据。", true, caches.Select(Cache).ToList(),
                () => (known.Process is { } process && isRunning(process)) || locks.Any(Native.VerifiedDelete.IsInUse) ? "程序正在运行（可能在后台），完全退出后重新扫描" : "");
        }

        foreach (var (name, folder, process, browser) in new[] { ("Firefox", @"Mozilla\Firefox\Profiles", "firefox.exe", true), ("Thunderbird", @"Thunderbird\Profiles", "thunderbird.exe", false) })
            yield return new("mozilla-" + name, browser ? Browsers : Apps, name + " 缓存", browser ? "网页图片、脚本等缓存。不影响登录状态、密码、历史记录和书签。" : "邮件里的网页图片等缓存，不影响邮件和账户。", true,
                Folders(L(folder)).SelectMany(d => new[] { "cache2", "startupCache" }.Select(c => Cache(Path.Combine(d.FullName, c)))).ToList(), Closed(process));
    }

    private static IEnumerable<string> FindChromium(string root, int depth)
    {
        foreach (var folder in Folders(root))
        {
            if (folder.Name is "Temp" or "Packages") continue;
            if (File.Exists(Path.Combine(folder.FullName, "Local State"))) yield return folder.FullName;
            else if (depth > 1) foreach (var inner in FindChromium(folder.FullName, depth - 1)) yield return inner;
        }
    }

    /// <summary>从路径里取出软件名：跳过 User Data、EBWebView 这类通用的文件夹名。</summary>
    internal static string NameOf(string relative)
    {
        string[] generic = ["User Data", "UserData", "EBWebView", "WebView2", "WebView2Data", "Default", "Local", "LocalState", "LocalCache", "Roaming", "Cache", "Data", "cef", "cef_cache", "webcache"];
        var parts = relative.Split('\\');
        var name = parts.LastOrDefault(p => !generic.Contains(p, StringComparer.OrdinalIgnoreCase)) ?? parts[0];
        // 商店应用的文件夹名是“发布者.应用_标识”
        var mark = name.LastIndexOf('_');
        return mark > 0 && name.Length - mark == 14 ? name.Substring(0, mark).Split('.').Last() : name;
    }

    // ---- 其他软件 ----

    private IEnumerable<JunkRule> AppRules()
    {
        // 内嵌网页的目录有的在根下，有的在 Default 等子目录下
        static List<JunkRoot> Web(IEnumerable<string> folders) => folders.SelectMany(f => Folders(f).Select(d => d.FullName).Prepend(f)).SelectMany(f => ProfileCaches.Take(3).Select(c => Cache(Path.Combine(f, c)))).ToList();
        const string rebuilt = "软件内置网页的缓存，会自动重建，不影响登录状态。";
        yield return new("steam", Apps, "Steam 网页缓存", rebuilt + "不影响已安装的游戏。", true, Web([L(@"Steam\htmlcache")]), Closed("steam.exe"));
        yield return new("epic", Apps, "Epic 网页缓存", rebuilt + "不影响已安装的游戏。", true, Web(Folders(L(@"EpicGamesLauncher\Saved")).Where(d => HasPrefix(d.Name, "webcache")).Select(d => d.FullName)), Closed("EpicGamesLauncher.exe"));
        yield return new("spotify", Apps, "Spotify 网页缓存", rebuilt + "不包括下载的歌曲。", true, Web([L(@"Spotify\Browser")]), Closed("Spotify.exe"));
        yield return new("rdp", Apps, "远程桌面缓存", "远程桌面连接保存的画面缓存。", true, [Cache(L(@"Microsoft\Terminal Server Client\Cache"))], Closed("mstsc.exe"));
        yield return new("app-logs", Apps, "常用软件日志", "微信、企业微信、QQ、WPS、OneDrive、Zoom 等软件的运行日志，7 天以前的。不包括聊天记录和文档。", true,
            new[] { R(@"Tencent\WeChat\Log"), R(@"Tencent\xwechat\log"), R(@"Tencent\WXWork\Log"), R(@"Tencent\Logs"), R(@"kingsoft\office6\log"), R(@"Zoom\logs"), L(@"Microsoft\OneDrive\logs"), L(@"Microsoft\OneDrive\setup\logs"), L(@"EpicGamesLauncher\Saved\Logs") }
                .Select(p => Logs(p)).ToList());
        yield return new("telegram", Apps, "Telegram 媒体缓存", "看过的图片和视频，需要时会从云端重新下载。不影响聊天记录和登录状态。", false,
            Folders(R(@"Telegram Desktop\tdata\user_data")).Prepend(new DirectoryInfo(R(@"Telegram Desktop\tdata\user_data"))).SelectMany(d => new[] { "cache", "media_cache" }.Select(c => Cache(Path.Combine(d.FullName, c)))).ToList(), Closed("Telegram.exe"));
        yield return new("cloudmusic", Apps, "网易云音乐缓存", "在线听过的歌曲缓存，再听时重新下载。不包括下载的歌曲。", false, [Cache(L(@"NetEase\CloudMusic\Cache\Cache"))], Closed("cloudmusic.exe"));
        yield return new("adobe", Apps, "Adobe 媒体缓存", "Premiere、After Effects 导入素材时生成，删除后打开项目会重新生成，需要一些时间。", false,
            new[] { "Media Cache Files", "Media Cache", "Peak Files" }.Select(n => Cache(R(@"Adobe\Common\" + n))).ToList(), Closed("Adobe Premiere Pro.exe", "AfterFX.exe", "Adobe Media Encoder.exe"));

        yield return new("shortcuts", System, "失效的快捷方式", "桌面和开始菜单里目标文件已经不存在的快捷方式。目标在移动硬盘或网络位置的不算。", false, []);
    }

    private IEnumerable<JunkRule> DeveloperRules()
    {
        JunkRule Rule(string id, string name, string[] folders, Func<string>? check = null) =>
            new("dev-" + id, Developer, name + " 缓存", "下载过的软件包，以后安装或构建时会重新下载，离线时会用不了。", false, folders.Select(Cache).ToList(), check);
        yield return Rule("npm", "npm", [L(@"npm-cache\_cacache"), L(@"npm-cache\_logs")], Closed("node.exe"));
        yield return Rule("yarn", "Yarn", [L(@"Yarn\Cache")], Closed("node.exe"));
        yield return Rule("pip", "pip", [L(@"pip\cache")], Closed("pip.exe"));
        yield return Rule("nuget", "NuGet 下载", [L(@"NuGet\v3-cache"), L(@"NuGet\http-cache"), L(@"NuGet\plugins-cache")]);
        yield return Rule("gradle", "Gradle", [Home(@".gradle\caches")], Closed("java.exe", "javaw.exe", "studio64.exe", "idea64.exe"));
        yield return Rule("cargo", "Cargo 下载", [Home(@".cargo\registry\cache")], Closed("cargo.exe"));
        yield return Rule("composer", "Composer", [L(@"Composer\files"), L(@"Composer\repo")]);
        yield return Rule("electron", "Electron 下载", [L(@"electron\Cache"), L(@"electron-builder\Cache")], Closed("node.exe"));
        yield return new("dev-go", Developer, "Go 构建缓存", "编译的中间结果，下次编译会慢一些。", false, [Cache(L("go-build"))], Closed("go.exe"));
    }
}
