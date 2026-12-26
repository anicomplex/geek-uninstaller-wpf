namespace PureUninstaller.Tests;

public class ReportTests
{
    [Fact]
    public void Personal_details_are_removed()
    {
        var r = new Redactor(@"C:\Users\zhang_01", "张小明", "DESKTOP-AB12CD");
        Assert.Equal(@"%USERPROFILE%\AppData\x", r.Clean(@"c:\users\ZHANG_01\AppData\x"));
        Assert.Equal(@"C:\Users\zhang_012\a".Replace("zhang_012", "<用户>"), r.Clean(@"C:\Users\zhang_012\a"));
        Assert.Equal(@"C:\Users\Public\a", r.Clean(@"C:\Users\Public\a"));
        Assert.Equal("由 <用户名> 在 <电脑名> 上", r.Clean("由 张小明 在 desktop-ab12cd 上"));
        Assert.Equal(@"HKU\<SID>\Software <邮箱>", r.Clean(@"HKU\S-1-5-21-111-222-333-1001\Software a.b@example.com"));
        Assert.Equal(@"D:\Tencent\<QQ号>\FileRecv\a.exe", r.Clean(@"D:\Tencent\123456789\FileRecv\a.exe"));
        Assert.Equal(@"E:\Tencent Files\<QQ号>\Image", r.Clean(@"E:\Tencent Files\123456789\Image"));
        Assert.Equal(@"E:\xwechat_files\<微信号>\msg", r.Clean(@"E:\xwechat_files\wxid_abc123_9f0e\msg"));
        Assert.Equal(@"C:\Program Files\Tencent\Weixin 4.2.0.13 26300.10251", r.Clean(@"C:\Program Files\Tencent\Weixin 4.2.0.13 26300.10251"));
        // 常见账户名不做全文替换，否则 Administrator 之类的字样会全部丢失。
        Assert.Equal("Administrator 权限", new Redactor(@"C:\Users\Administrator", "Administrator", "PC").Clean("Administrator 权限"));
    }

    [Fact]
    public void Report_survives_broken_parts_and_hides_the_user()
    {
        using var box = new Sandbox();
        var logs = Directory.CreateDirectory(Path.Combine(box.Root, "Logs")).FullName;
        File.WriteAllText(Path.Combine(logs, "20260101.log"),
            "10:00:00 [INFO] 正常\r\n10:00:01 [ERROR] 出错了\nSystem.Exception: ```boom``` C:\\Users\\zhang_01\\x\r\n   at Foo()\r\n10:00:02 [WARN] 同样的\r\n10:00:03 [WARN] 同样的\r\n10:00:04 [INFO] 删除失败：C:\\a|b\r\n");
        var app = new InstalledApp { Id = "1", Name = "A|B_*软件", Version = "1.0", UninstallString = @"C:\nope\un.exe", InstallLocation = @"C:\Users\zhang_01\App" };
        var builder = new ReportBuilder(box.Layout, box.Guard, new Redactor(@"C:\Users\zhang_01", "zhang_01", "PC-SECRET"))
        {
            LogFolder = logs, GetDesktopApps = () => [app], GetStoreApps = () => throw new InvalidOperationException("商店坏了"),
            Records = new InstallRecordStore(Path.Combine(box.Root, "none")),
        };
        var md = builder.Build(new ReportOptions { Description = "zhang_01 点了没反应", AppVersion = "9.9" });

        Assert.DoesNotContain("zhang_01", md);
        Assert.Contains("商店坏了", md);
        Assert.Contains("| 读取桌面程序 | 正常 | 1 个 |", md);
        Assert.Contains("| 读取商店应用 | 失败 |", md);
        Assert.Contains(@"A\|B\_\*软件", md);
        Assert.Contains("卸载程序缺失", md);
        Assert.Contains("**WARN** ×2 同样的", md);
        Assert.Contains("删除失败", md);
        Assert.Contains("````text", md);                      // 内容含 ``` 时围栏加长
        foreach (var title in new[] { "## 环境", "## 自检", "## 错误和警告", "## 软件", "## 最近日志" }) Assert.Contains(title, md);

        var brief = builder.Build(new ReportOptions { IncludeApps = false });
        Assert.DoesNotContain(@"A\|B", brief);
    }

    [Fact]
    public void Theme_choice_is_saved()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "s.json");
        new AppSettings { LightTheme = "oat", DarkTheme = "ink", UseMotion = false }.Save(file);
        Assert.Equal(("oat", "ink"), (AppSettings.Load(file).LightTheme, AppSettings.Load(file).DarkTheme));
        Assert.False(AppSettings.Load(file).UseMotion);
        Assert.True(AppSettings.Load(file + ".missing").UseMotion);
    }
}
