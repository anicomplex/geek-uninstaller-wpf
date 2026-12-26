using Microsoft.Win32;

namespace PureUninstaller.Tests;

public class UsageTests
{
    private static byte[] Assist(int count, DateTime? last)
    {
        var data = new byte[72];
        BitConverter.GetBytes(count).CopyTo(data, 4);
        BitConverter.GetBytes(last?.ToFileTimeUtc() ?? 0).CopyTo(data, 60);
        return data;
    }

    /// <summary>新账户里预置的假记录：14 次，前台正好 7 分钟。</summary>
    private static byte[] Preset(DateTime last)
    {
        var data = Assist(14, last);
        BitConverter.GetBytes(420_000).CopyTo(data, 12);
        return data;
    }

    private static byte[] Ran(DateTime last) => [.. BitConverter.GetBytes(last.ToFileTimeUtc()), .. new byte[16]];

    private static UsageReader Reader(Sandbox box, (string, object)[] programs, (string, object)[] shortcuts, (string, object)[] runs, params string[] autoStart)
    {
        (string, object)[] Encode((string Name, object Value)[] values) => values.Select(v => (UsageReader.Rot13(v.Name), v.Value)).ToArray();
        var root = box.MakeKey(box.Id);
        box.MakeKey(box.Id + @"\UA\{CEBFF5CD-ACE2-4F4F-9178-9926F41749EA}\Count", Encode(programs));
        box.MakeKey(box.Id + @"\UA\{F4E57C4B-2036-45F0-A9AB-443BCFE33D9F}\Count", Encode(shortcuts));
        return new UsageReader(box.Layout, box.Guard)
        {
            UserAssist = root with { Path = root.Path + @"\UA" }, Activity = [box.MakeKey(box.Id + @"\Bam", runs)],
            AutoStarts = () => autoStart.Select(a => new AutoStartEntry(LeftoverKind.Service, "x", a, null, null)).ToList(),
            Device = p => p.StartsWith(@"\Device\V1\") ? p[11..] : null,
        };
    }

    [Fact]
    public void Launches_and_runs_are_matched_to_the_right_software()
    {
        using var box = new Sandbox();
        var now = DateTime.Now;
        string Dir(string name) => Path.Combine(box.Layout.ProgramFiles, name);
        InstalledApp App(string name, string? dir = null) => new() { Id = name, Name = name, InstallLocation = dir ?? Dir(name) };
        var link = Path.Combine(box.Layout.CommonStartMenu, "Programs", "编辑器.lnk");
        var exe = box.MakeFile(Path.Combine(Dir("Editor"), "bin", "editor.exe"));
        ShellLink.RunSta(() => { ShellLink.Create(link, exe); return 0; });

        var apps = new List<InstalledApp>
        {
            App("Editor"), App("Editor Plugin", Path.Combine(Dir("Editor"), "plugin")), App("Launcher Only"), App("Tray"), App("Tray Used"), App("Never"), App("Only Removed"),
            App("Wrong Place", box.Layout.ProgramFiles), new() { Id = "Msi Tool", Name = "Msi Tool" },
            new() { Id = "S", Name = "Calc", Kind = AppKind.Store, PackageFamilyName = "Calc_abc" }, new() { Id = "S2", Name = "Calc2", Kind = AppKind.Store, PackageFamilyName = "Calc_abcd" },
            new() { Id = "S3", Name = "Hub", Kind = AppKind.Store, PackageFamilyName = "Hub_abc" },
        };
        var usage = Reader(box,
            [
                (exe, Assist(5, now.AddDays(-3))), (Path.Combine(Dir("Editor"), "viewer.exe"), Assist(2, now.AddDays(-9))), (Path.Combine(Dir("Editor"), "plugin", "p.exe"), Assist(1, now.AddDays(-40))),
                (Path.Combine(Dir("Tray Used"), "t.exe"), Assist(4, now.AddDays(-60))), (Path.Combine(Dir("Only Removed"), "unins000.exe"), Assist(1, now)),
                (Path.Combine(Dir("Never"), "zero.exe"), Assist(0, null)), ("UEME_CTLSESSION", new byte[1612]), ("short", new byte[16]), ("Calc_abc!App", Assist(12, now.AddDays(-1))),
                ("Hub_abc!App", Preset(now)),
            ],
            [(link, Assist(6, now.AddDays(-2))), (Path.Combine(box.Layout.CommonStartMenu, "Programs", "Msi Tool.lnk"), Assist(3, now.AddDays(-400)))],
            [
                (@"\Device\V1\" + Path.Combine(Dir("Launcher Only"), "l.exe"), Ran(now)), (@"\Device\V1\" + Path.Combine(Dir("Tray"), "t.exe"), Ran(now)),
                (@"\Device\V1\" + Path.Combine(Dir("Tray Used"), "t.exe"), Ran(now)), (@"\Device\V9\x.exe", Ran(now)), ("Calc_abcd", Ran(now)), ("Version", 1),
            ],
            Path.Combine(Dir("Tray"), "t.exe"), Path.Combine(Dir("Tray Used"), "t.exe")).Read(apps);

        string Text(string id) => usage[id].Text(now);
        // 程序 5+2 次，快捷方式 6 次：同一次打开会各记一条，取较大的。
        Assert.Equal("2 天前 · 7 次", Text("Editor"));
        Assert.Equal("1 个月前 · 1 次", Text("Editor Plugin"));
        Assert.Equal("今天", Text("Launcher Only"));
        Assert.Equal("今天运行过", Text("Tray"));
        Assert.Equal("2 个月前 · 4 次", Text("Tray Used"));
        Assert.Equal("无记录", Text("Never"));
        Assert.Equal("无记录", Text("Only Removed"));
        Assert.Equal("无记录", Text("Wrong Place"));
        Assert.Equal("1 年前 · 3 次", Text("Msi Tool"));
        Assert.Equal("昨天 · 12 次", Text("S"));
        Assert.Equal("今天运行过", Text("S2"));
        Assert.Equal("无记录", Text("S3"));

        foreach (var app in apps) app.Usage = usage[app.Id];
        var csv = AppListExporter.ToCsv(apps);
        Assert.Contains($",{now.AddDays(-1):yyyy-MM-dd HH:mm},12,", csv);
        Assert.DoesNotContain($"\"Tray\",\"\",\"\",,{now:yyyy-MM-dd}", csv);
    }

    [Fact]
    public void Missing_records_do_not_break_the_list()
    {
        using var box = new Sandbox();
        var reader = new UsageReader(box.Layout, box.Guard) { UserAssist = new(RegistryHive.CurrentUser, @"SOFTWARE\" + box.Id), Activity = [], AutoStarts = () => [] };
        Assert.Equal("无记录", reader.Read([box.MakeApp("A")]).Single().Value.Text(DateTime.Now));
        Assert.Empty(new UsageReader(box.Layout, box.Guard) { UserAssist = reader.UserAssist, Activity = [], AutoStarts = () => throw new InvalidOperationException() }.Read([box.MakeApp("A")]));
        Assert.Null(UsageReader.Resolve("{00000000-1111-2222-3333-444444444444}\\x.exe"));
        Assert.Equal("Microsoft.Windows.Explorer", UsageReader.Rot13("Zvpebfbsg.Jvaqbjf.Rkcybere"));
    }
}
