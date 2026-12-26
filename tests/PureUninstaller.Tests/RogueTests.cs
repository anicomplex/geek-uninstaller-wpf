using PureUninstaller.Core.Native;

namespace PureUninstaller.Tests;

public class RogueTests
{
    private static readonly RogueRuleSet Rules = RogueRuleSet.LoadBuiltIn();
    private static RogueRule? Match(string name, string publisher = "") =>
        Rules.Rules.FirstOrDefault(r => RogueDetector.Matches(r, new InstalledApp { Id = name, Name = name, Publisher = publisher }));

    [Theory]
    [InlineData("2345看图王 v10.9", "2345")] [InlineData("快压 3.3.3.5", "kuaizip")] [InlineData("Flash Helper Service", "flash-helper")]
    [InlineData("小黑记事本", "generic-bundles")] [InlineData("鲁大师 6.1", "ludashi")] [InlineData("McAfee WebAdvisor", "mcafee-addons")]
    [InlineData("360安全卫士", "360")] [InlineData("驱动精灵", "drivergenius")]
    [InlineData("速压 1.0", "kuaizip")] [InlineData("ABC看图", "generic-bundles")] [InlineData("DX强力修复", "dxrepair")] [InlineData("Clover 3.5.4", "clover")]
    public void Known_products_match(string name, string rule) => Assert.Equal(rule, Match(name)?.Id);

    [Theory]
    [InlineData("微信")] [InlineData("QQ")] [InlineData("腾讯会议")] [InlineData("腾讯视频")] [InlineData("WPS Office")] [InlineData("搜狗输入法")] [InlineData("百度网盘")]
    [InlineData("网易云音乐")] [InlineData("华为电脑管家")] [InlineData("联想电脑管家")] [InlineData("小米电脑管家")] [InlineData("7-Zip 24.08 (x64)")] [InlineData("Bandizip")] [InlineData("Google Chrome")]
    [InlineData("Mozilla Firefox (x64 zh-CN)")] [InlineData("Microsoft Edge")] [InlineData("Steam")] [InlineData("Visual Studio Code")] [InlineData("Intel Driver & Support Assistant")]
    [InlineData("NVIDIA 图形驱动程序 566.36")] [InlineData("Adobe Flash Player 32 PPAPI")] [InlineData("McAfee LiveSafe")] [InlineData("Everything 1.4")] [InlineData("Python 3.12")] [InlineData("迅雷")]
    [InlineData("微软电脑管家")] [InlineData("钉钉")] [InlineData("Wallpaper Engine")] [InlineData("Conduit")]
    [InlineData("DirectX 修复工具")] [InlineData("DirectX Repair")] [InlineData("Clover Configurator")] [InlineData("爱奇艺")] [InlineData("酷我音乐")] [InlineData("福昕阅读器")] [InlineData("爱剪辑")]
    public void Legitimate_products_do_not_match(string name) => Assert.Null(Match(name));

    [Fact]
    public void Rules_are_well_formed()
    {
        Assert.Equal(Rules.Rules.Count, Rules.Rules.Select(r => r.Id).Distinct().Count());
        Assert.All(Rules.Rules, r =>
        {
            Assert.NotEmpty(r.Names.Concat(r.Files).Concat(r.Services));
            Assert.True(r.Source.Length == 0 || r.Source.StartsWith("https://") && r.Evidence.Length > 0, r.Id);
            Assert.NotEmpty(r.Reason);
            Assert.NotEmpty(r.Category);
            // 防止通配写得过宽，把所有程序都命中。
            Assert.All(r.Names.Concat(r.Publishers).Concat(r.Services), p => Assert.True(p.Replace("*", "").Trim().Length >= 2, p));
            Assert.All(r.Files, f => Assert.DoesNotContain("*", f));
        });
        Assert.Equal(RogueLevel.Optional, Rules.Rules.Single(r => r.Id == "360").Level);
    }

    [Fact]
    public void Traces_and_running_processes_are_collected_without_the_app()
    {
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Layout.ProgramFilesX86, "KuaiZip", "X86", "KuaiZip.exe"));
        var findings = new RogueDetector(box.Layout, box.Guard, Rules).Scan([], [new(1234, "KuaiZip.exe", exe)],
            [new(LeftoverKind.Service, "KuaiZipUpdateChecker", @"C:\ProgramData\kz\up.dll", null, null), new(LeftoverKind.Service, "Spooler", box.Layout.Windows + @"\System32\spoolsv.exe", null, null)],
            [], null, default);
        var f = Assert.Single(findings);
        Assert.Null(f.App);
        Assert.Single(f.RunningProcesses);
        Assert.Contains(f.Traces, t => t.Kind == LeftoverKind.Folder);
        Assert.Contains(f.Traces, t => t.Kind == LeftoverKind.Service && t.Path == "KuaiZipUpdateChecker");
        Assert.DoesNotContain(f.Traces, t => t.Path == "Spooler");
        Assert.Empty(new RogueDetector(box.Layout, box.Guard, Rules).Scan([], [], [], [f.Key], null, default));
    }

    /// <summary>文件名会重名，单凭它命中的项目不能默认勾选；有服务名或目录佐证的才可以。</summary>
    [Fact]
    public void File_name_alone_is_never_checked_by_default()
    {
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Layout.ProgramFiles, "SomeTool", "PCUpdateHelper.exe"));
        List<RogueFinding> Scan(AutoStartEntry entry) => new RogueDetector(box.Layout, box.Guard, Rules).Scan([], [], [entry], [], null, default);
        var weak = Assert.Single(Scan(new(LeftoverKind.Service, "SomeTool", exe, null, null)));
        Assert.Equal("pcupdate-service", weak.Rule.Id);
        Assert.True(weak.IsWeak);
        Assert.False(weak.CheckedByDefault);
        Assert.True(Assert.Single(Scan(new(LeftoverKind.Service, "KuaiZipUpdateChecker", @"C:\ProgramData\kz\up.dll", null, null))).CheckedByDefault);
    }

    [Theory]
    [InlineData(@"C:\x\chrome.exe", "http://www.hao123.com/?tn=1", true, "")]
    [InlineData(@"C:\x\msedge.exe", "--profile-directory=Default \"https://nav.example/\"", true, "--profile-directory=Default")]
    [InlineData(@"C:\x\chrome.exe", "--app=https://mail.google.com/", false, "--app=https://mail.google.com/")]
    [InlineData(@"C:\x\chrome.exe", "--profile-directory=\"Profile 1\"", false, "--profile-directory=\"Profile 1\"")]
    [InlineData(@"C:\x\other.exe", "http://www.hao123.com", false, "")]
    public void Shortcut_hijack(string target, string args, bool hijacked, string cleaned)
    {
        Assert.Equal(hijacked, BrowserShortcutScanner.IsHijacked(target, args));
        Assert.Equal(cleaned, BrowserShortcutScanner.StripUrls(args));
    }

    [Fact]
    public void Hijacked_shortcut_is_repaired_not_deleted()
    {
        using var box = new Sandbox();
        var chrome = box.MakeFile(Path.Combine(box.Layout.ProgramFiles, "Google", "Chrome", "chrome.exe"));
        var link = Path.Combine(box.Layout.UserDesktop, "Chrome.lnk");
        ShellLink.RunSta(() => { ShellLink.Create(link, chrome, "--incognito http://www.example-nav.com/?a=1"); return 0; });
        var item = Assert.Single(BrowserShortcutScanner.Scan(box.Layout));
        Assert.Equal(RemovalStatus.Deleted, box.Remover().Remove([item])[0].Status);
        var fixedLink = ShellLink.RunSta(() => ShellLink.Read(link))!;
        Assert.Equal("--incognito", fixedLink.Arguments);
        Assert.Equal(chrome, fixedLink.Target, ignoreCase: true);
    }

    [Fact]
    public void Broken_user_rules_fall_back_to_built_in()
    {
        using var box = new Sandbox();
        var file = box.MakeFile(Path.Combine(box.Root, "r.json"), "{ not json");
        var (rules, error) = RogueRuleSet.LoadAll(file);
        Assert.NotNull(error);
        Assert.Equal(Rules.Rules.Count, rules.Rules.Count);
        File.WriteAllText(file, RogueRuleSet.UserTemplate);
        (rules, error) = RogueRuleSet.LoadAll(file);
        Assert.Null(error);
        Assert.Equal(Rules.Rules.Count + 1, rules.Rules.Count);
    }
}
