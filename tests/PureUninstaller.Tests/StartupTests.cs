using Microsoft.Win32;

namespace PureUninstaller.Tests;

public class StartupTests
{
    private const string Run = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run";
    private const string Approved = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\";

    private static StartupManager Manager(Sandbox box) => new(box.Layout, box.Guard, Path.Combine(box.Root, "startup.json"));

    [Fact]
    public void Logon_entry_can_be_switched_off_and_on_without_losing_it()
    {
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Layout.ProgramFiles, box.Id, "a.exe"));
        var app = box.MakeApp("App" + box.Id, Path.GetDirectoryName(exe));
        using var run = Registry.CurrentUser.CreateSubKey(Run);
        try
        {
            run.SetValue(box.Id, $"\"{exe}\" /tray");
            run.SetValue(box.Id + "Dead", @"C:\no such dir\gone.exe");
            var manager = Manager(box);
            StartupItem Item() => manager.Scan([app]).Single(i => i.Name == box.Id);
            Assert.True(Item() is { IsEnabled: true, IsBroken: false, Kind: StartupKind.Logon } first && ReferenceEquals(first.App, app));
            Assert.True(manager.Scan([]).Single(i => i.Name == box.Id + "Dead").IsBroken);

            Assert.Equal("", manager.SetEnabled(Item(), false));
            Assert.False(Item().IsEnabled);
            Assert.Equal($"\"{exe}\" /tray", run.GetValue(box.Id));
            using (var key = Registry.CurrentUser.OpenSubKey(Approved + "Run"))
            {
                var data = (byte[])key!.GetValue(box.Id)!;
                Assert.Equal((12, 3), (data.Length, data[0]));
                Assert.Equal(DateTime.UtcNow, DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 4)), TimeSpan.FromMinutes(1));
            }
            Assert.Equal("", manager.SetEnabled(Item(), true));
            Assert.True(Item().IsEnabled);
        }
        finally
        {
            run.DeleteValue(box.Id, false);
            run.DeleteValue(box.Id + "Dead", false);
            using var key = Registry.CurrentUser.OpenSubKey(Approved + "Run", true);
            key?.DeleteValue(box.Id, false);
        }
    }

    [Fact]
    public void Startup_folder_shortcut_is_listed_and_switched()
    {
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Layout.ProgramFiles, box.Id, "a.exe"));
        var folder = Directory.CreateDirectory(Path.Combine(box.Layout.UserStartMenu, "Programs", "Startup")).FullName;
        ShellLink.RunSta(() => { ShellLink.Create(Path.Combine(folder, box.Id + ".lnk"), exe, "-q"); return 0; });
        box.MakeFile(Path.Combine(folder, "desktop.ini"));
        var manager = Manager(box);
        StartupItem Item() => Assert.Single(manager.Scan([]), i => i.Location.StartsWith(folder, StringComparison.OrdinalIgnoreCase));
        Assert.Equal(exe, Item().Executable, ignoreCase: true);
        try
        {
            Assert.Equal("", manager.SetEnabled(Item(), false));
            Assert.False(Item().IsEnabled);
        }
        finally
        {
            using var key = Registry.CurrentUser.OpenSubKey(Approved + "StartupFolder", true);
            key?.DeleteValue(box.Id + ".lnk", false);
        }
    }

    [Theory]
    [InlineData("<LogonTrigger/>", "", true, "登录时")]
    [InlineData("<LogonTrigger><Enabled>false</Enabled></LogonTrigger><CalendarTrigger/><TimeTrigger/>", "<Enabled>false</Enabled>", false, "定时")]
    [InlineData("", "<Enabled>true</Enabled>", true, "手动")]
    public void Task_state_is_read_from_its_definition(string triggers, string settings, bool enabled, string when)
    {
        using var box = new Sandbox();
        var file = box.MakeFile(Path.Combine(box.Root, "t.xml"),
            $"<Task xmlns=\"http://schemas.microsoft.com/windows/2004/02/mit/task\"><Triggers>{triggers}</Triggers><Settings>{settings}</Settings></Task>");
        Assert.Equal((enabled, when), StartupManager.ReadTask(file));
        Assert.Null(StartupManager.ReadTask(box.MakeFile(Path.Combine(box.Root, "bad.xml"), "<x")));
    }

    /// <summary>脚本宿主虽在 Windows 目录里，但运行的是第三方脚本，不能藏起来。</summary>
    [Fact]
    public void Windows_items_are_hidden_but_script_hosts_are_not()
    {
        using var box = new Sandbox();
        var manager = Manager(box);
        string Sys(string name) => box.MakeFile(Path.Combine(box.Layout.Windows, "System32", name));
        Assert.True(manager.IsWindowsOwn(Sys("SecurityHealthSystray.exe")));
        Assert.True(manager.IsWindowsOwn("SecurityHealthSystray.exe"));
        Assert.False(manager.IsWindowsOwn(Sys("wscript.exe")));
        Assert.False(manager.IsWindowsOwn("cmd.exe"));
        Assert.False(manager.IsWindowsOwn(@"C:\Program Files\x\y.exe"));
    }

    [Fact]
    public void Popup_is_traced_to_its_program()
    {
        using var box = new Sandbox();
        var exe = box.MakeFile(Path.Combine(box.Layout.ProgramFiles, "Pop Up", "bin", "tip.exe"));
        var dll = box.MakeFile(Path.Combine(box.Layout.Roaming, "ad ware", "ad.dll"));
        var app = box.MakeApp("Popper", Path.Combine(box.Layout.ProgramFiles, "Pop Up"));
        AutoStartEntry[] starts = [new(LeftoverKind.ScheduledTask, @"\PopTask", exe, null, null), new(LeftoverKind.Service, "Other", @"C:\x.exe", null, null)];
        PopupSource Analyze(string path, string command = "") => WindowInspector.Analyze(new(IntPtr.Zero, 1, path, "广告", command), [app], starts, box.Layout, box.Guard);

        var popup = Analyze(exe);
        Assert.Equal((PopupOwner.Program, app, 1), (popup.Owner, popup.App, popup.StartedBy.Count));

        var rundll = Path.Combine(box.Layout.Windows, "System32", "rundll32.exe");
        var hosted = Analyze(rundll, $"\"{rundll}\" \"{dll}\",Show 1");
        Assert.Equal((PopupOwner.Program, dll, "rundll32.exe", null), (hosted.Owner, hosted.Program, hosted.Host, hosted.App));
        Assert.Equal(PopupOwner.Windows, Analyze(rundll).Owner);
        Assert.Equal(PopupOwner.Windows, Analyze(Path.Combine(box.Layout.Windows, "explorer.exe")).Owner);
        Assert.Equal(PopupOwner.Browser, Analyze(@"C:\Program Files\Google\Chrome\Application\chrome.exe").Owner);

        var script = box.MakeFile(Path.Combine(box.Root, "a b.vbs"));
        Assert.Equal(script, WindowInspector.Script(new CommandLine("wscript.exe", $"//B //Nologo \"{script}\" x")), ignoreCase: true);
        Assert.Null(WindowInspector.Script(new CommandLine("cmd.exe", "/c echo hi")));
    }

    [Fact]
    public void Command_line_of_a_process_is_readable()
    {
        Assert.SkipWhen(RealWindowsTests.IsWine, "需要真实的 Windows");
        var text = NativeMethods.GetProcessCommandLine(System.Diagnostics.Process.GetCurrentProcess().Id);
        Assert.Contains("PureUninstaller.Tests", text);
    }
}
