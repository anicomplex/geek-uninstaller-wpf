namespace PureUninstaller.Tests;

public class CompatTests
{
    [Theory]
    [InlineData(@"C:\a\b.exe", "b.exe", ".exe", "b")]
    [InlineData("C:\\a\\we\"ird|<x>.dll", "we\"ird|<x>.dll", ".dll", "we\"ird|<x>")]
    [InlineData(@"C:\a\", "", "", "")]
    [InlineData("noext", "noext", "", "noext")]
    public void File_names_never_throw(string path, string name, string ext, string stem) =>
        Assert.Equal((name, ext, stem), (Compat.FileName(path), Compat.Extension(path), Compat.FileStem(path)));

    [Fact]
    public void Garbage_uninstall_strings_do_not_crash_detection()
    {
        foreach (var raw in new[] { "\"C:\\a|b\\<x>.exe\" /q", "C:\\a\"b.exe", "|||", "\"", "\"\"", "C:\\x\ty\\u.exe", "::", "cmd /c \"echo > x\"" })
        {
            var app = new InstalledApp { Id = "x", Name = "x", UninstallString = raw, DisplayIcon = raw, InstallLocation = raw };
            UninstallCommandBuilder.Build(app, true);
            UninstallCommandBuilder.IsUninstallerMissing(app);
            using var box = new Sandbox();
            box.Scanner.Scan(app, []);
        }
    }

    [Theory]
    [InlineData(new[] { "/tn", @"\My Task", "/f" }, "/tn \"\\My Task\" /f")]
    [InlineData(new[] { @"C:\a b\" }, "\"C:\\a b\\\\\"")]
    [InlineData(new[] { "say \"hi\"" }, "\"say \\\"hi\\\"\"")]
    [InlineData(new[] { "" }, "\"\"")]
    public void Arguments_are_quoted(string[] args, string expected) => Assert.Equal(expected, Compat.JoinArguments(args));

    [Fact]
    public void Replace_and_byte_search()
    {
        Assert.Equal("X-X-c", Compat.Replace("ab-AB-c", "ab", "X", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(2, new byte[] { 1, 1, 1, 2, 9 }.IndexOf([1, 2]));
        Assert.Equal(-1, new byte[] { 1, 1, 1 }.IndexOf([1, 2]));
    }

    [Fact]
    public void Settings_round_trip_and_read_files_from_version_1_0()
    {
        using var box = new Sandbox();
        var file = Path.Combine(box.Root, "s", "settings.json");
        new AppSettings { Theme = ThemeChoice.Dark, UseRecycleBin = false, TrustedFindings = ["360#HKLM\\\"x\"\n", "快压"] }.Save(file);
        var back = AppSettings.Load(file);
        Assert.Equal(ThemeChoice.Dark, back.Theme);
        Assert.False(back.UseRecycleBin);
        Assert.True(back.SilentBatch);
        Assert.True(back.TrustedFindings.SetEquals(["360#HKLM\\\"x\"\n", "快压"]));

        File.WriteAllText(file, "{\r\n  \"Theme\": \"Light\",\r\n  \"SilentBatch\": false,\r\n  \"TrustedFindings\": [ \"a\" ]\r\n}");
        Assert.Equal((ThemeChoice.Light, false, true), (AppSettings.Load(file).Theme, AppSettings.Load(file).SilentBatch, AppSettings.Load(file).AutoCleanBatch));

        File.WriteAllText(file, "[1,2");
        Assert.Equal(ThemeChoice.System, AppSettings.Load(file).Theme);
    }

    [Theory]
    [InlineData("{\"rules\":[{\"name\":\"x\"}]}", "id")]
    [InlineData("{\"rules\":[{\"id\":\"a\",\"name\":\"x\",\"names\":\"y\"}]}", "names")]
    [InlineData("{\"rules\":[{\"id\":\"a\",\"name\":\"x\",\"level\":\"Bad\"}]}", "level")]
    [InlineData("[]", "对象")]
    public void Rule_mistakes_name_the_field(string json, string hint) => Assert.Contains(hint, Assert.Throws<FormatException>(() => RogueRuleSet.Parse(json)).Message);
}
