namespace PureUninstaller.Tests;

public class CommandTests
{
    private static InstalledApp App(string? uninstall, string keyName = "Foo", string? quiet = null, bool msi = false) => new()
    {
        Id = keyName, Name = "Foo", UninstallString = uninstall, QuietUninstallString = quiet, IsMsi = msi,
        RegistryKey = new(Microsoft.Win32.RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\" + keyName),
    };

    [Theory]
    [InlineData("\"C:\\Program Files\\Foo\\unins000.exe\" /x", @"C:\Program Files\Foo\unins000.exe", "/x")]
    [InlineData(@"C:\Program Files\Foo Bar\uninst.exe", @"C:\Program Files\Foo Bar\uninst.exe", "")]
    [InlineData(@"C:\Program Files\Foo Bar\uninst.exe /a /b", @"C:\Program Files\Foo Bar\uninst.exe", "/a /b")]
    [InlineData(@"C:\Foo\app.executor\un.exe -q", @"C:\Foo\app.executor\un.exe", "-q")]
    public void Parses_quoted_and_unquoted_paths(string raw, string file, string args)
    {
        var cmd = CommandLine.Parse(raw)!;
        Assert.Equal(file, cmd.FileName);
        Assert.Equal(args, cmd.Arguments);
    }

    [Fact]
    public void Bare_system_tools_resolve_to_system32() =>
        Assert.Equal(Path.Combine(Environment.SystemDirectory, "msiexec.exe"), CommandLine.Parse("MsiExec.exe /X{A}")!.FileName, ignoreCase: true);

    [Fact]
    public void Prefers_existing_file_over_shorter_prefix()
    {
        using var box = new Sandbox();
        var real = box.MakeFile(Path.Combine(box.Root, "a.exe folder", "un.exe"));
        Assert.Equal(real, CommandLine.Parse(real + " /q")!.FileName);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("  ")]
    public void Empty_is_null(string? raw) => Assert.Null(CommandLine.Parse(raw));

    [Fact]
    public void Icon_path_and_index()
    {
        Assert.Equal((@"C:\a,b\c.exe", -3), CommandLine.ParseIcon("\"C:\\a,b\\c.exe\",-3"));
        Assert.Equal((@"C:\a.ico", 0), CommandLine.ParseIcon(@"C:\a.ico"));
    }

    [Fact]
    public void Msi_install_switch_becomes_uninstall()
    {
        const string guid = "{12345678-1234-1234-1234-1234567890AB}";
        var loud = UninstallCommandBuilder.Build(App($"MsiExec.exe /I{guid}", guid, msi: true), false)!;
        Assert.Equal("/X" + guid, loud.Command.Arguments);
        var silent = UninstallCommandBuilder.Build(App($"MsiExec.exe /I{guid}", guid, msi: true), true)!;
        Assert.Equal($"/X{guid} /qn /norestart", silent.Command.Arguments);
        Assert.True(silent.IsSilent);
    }

    [Fact]
    public void Inno_gets_silent_switches_once()
    {
        var cmd = UninstallCommandBuilder.Build(App("\"C:\\F\\unins000.exe\" /NORESTART", "Foo_is1"), true)!;
        Assert.Equal(InstallerType.Inno, cmd.Type);
        Assert.Equal("/NORESTART /VERYSILENT /SUPPRESSMSGBOXES", cmd.Command.Arguments);
    }

    [Fact]
    public void Unknown_installer_never_gets_guessed_switches()
    {
        var cmd = UninstallCommandBuilder.Build(App(@"C:\Foo\remove.exe"), true)!;
        Assert.False(cmd.IsSilent);
        Assert.Equal("", cmd.Command.Arguments);
        Assert.False(UninstallCommandBuilder.SupportsSilent(App(@"C:\Foo\remove.exe")));
    }

    [Fact]
    public void Quiet_string_wins_when_silent() =>
        Assert.Equal("--quiet", UninstallCommandBuilder.Build(App(@"C:\F\u.exe", quiet: @"C:\F\u.exe --quiet"), true)!.Command.Arguments);

    [Fact]
    public void Csv_escapes_formulas_and_quotes()
    {
        var csv = AppListExporter.ToCsv([new InstalledApp { Id = "1", Name = "=cmd()\"x" }]);
        Assert.Contains("\"'=cmd()\"\"x\"", csv);
        Assert.Contains("&lt;b&gt;", AppListExporter.ToHtml([new InstalledApp { Id = "1", Name = "<b>" }]));
    }

    [Theory]
    [InlineData("20260131", 2026, 1, 31)]
    [InlineData("2026/1/5", 2026, 1, 5)]
    public void Install_dates(string text, int y, int m, int d) => Assert.Equal(new DateTime(y, m, d), RegistryAppProvider.ParseDate(text));

    [Fact]
    public void Bad_install_date_is_null() => Assert.Null(RegistryAppProvider.ParseDate("99999999"));

    [Fact]
    public void Missing_uninstaller_is_detected()
    {
        Assert.True(UninstallCommandBuilder.IsUninstallerMissing(App(@"C:\nope\un.exe")));
        Assert.True(UninstallCommandBuilder.IsUninstallerMissing(App(null)));
        Assert.False(UninstallCommandBuilder.IsUninstallerMissing(App("cmd.exe /c echo")));
    }
}
