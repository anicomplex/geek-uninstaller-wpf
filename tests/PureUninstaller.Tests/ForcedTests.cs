namespace PureUninstaller.Tests;

public class ForcedTests
{
    private static (InstalledApp? App, bool Matched, string Error) Resolve(Sandbox box, string? name, string? folder, params InstalledApp[] installed) =>
        ForcedUninstall.Resolve(name, "", folder, installed, box.Layout, box.Guard);

    [Fact]
    public void Unlisted_folder_is_found_with_its_shortcut_even_when_the_name_differs()
    {
        using var box = new Sandbox();
        var dir = Path.Combine(box.Layout.ProgramFiles, "Oddly");
        var exe = box.MakeFile(Path.Combine(dir, "bin", "main.exe"));
        var link = Path.Combine(box.Layout.UserDesktop, "x.lnk");
        ShellLink.RunSta(() => { ShellLink.Create(link, exe); return 0; });

        var (target, error) = ForcedUninstall.Inspect(link);
        Assert.Equal("", error);
        Assert.Equal(dir, target!.Folder, true);

        var (app, matched, reason) = Resolve(box, box.Id + "完全不同", target.Folder);
        Assert.Equal("", reason);
        Assert.False(matched);
        var items = box.Scanner.Scan(app!, []);
        Assert.Contains(items, i => i.Kind == LeftoverKind.Folder && PathUtil.Same(i.Path, dir) && i.Confidence == Confidence.High);
        Assert.Contains(items, i => i.Kind == LeftoverKind.File && PathUtil.Same(i.Path, link) && i.Confidence == Confidence.High);
    }

    [Fact]
    public void Installed_program_is_matched_so_its_entry_goes_too()
    {
        using var box = new Sandbox();
        var dir = Path.Combine(box.Layout.ProgramFiles, box.Id);
        box.MakeFile(Path.Combine(dir, "a.exe"));
        var app = box.MakeApp(box.Id, dir);
        Assert.Same(app, Resolve(box, "别的名字", dir, app).App);
        Assert.Same(app, Resolve(box, box.Id.ToUpperInvariant() + " 1.2.3", null, app).App);
        Assert.Contains(box.Scanner.Scan(app, [app]), i => i.Reason == "卸载条目");
    }

    [Fact]
    public void Dangerous_or_ambiguous_input_is_rejected()
    {
        using var box = new Sandbox();
        var a = box.MakeApp("Alpha" + box.Id, Path.Combine(box.Layout.ProgramFiles, "Vendor", "Alpha"));
        Directory.CreateDirectory(Path.Combine(a.InstallLocation!, "sub"));
        void Rejects(string? name, string? folder) { var r = Resolve(box, name, folder, a); Assert.Null(r.App); Assert.NotEqual("", r.Error); }
        Rejects("", "");
        Rejects("setup", null);
        Rejects("x", @"relative\path");
        Rejects("x", box.Layout.ProgramFiles);
        Rejects("x", box.Layout.UserDesktop);
        Rejects("x", Path.Combine(box.Layout.ProgramFiles, "Missing"));
        Rejects("x", Path.Combine(box.Layout.ProgramFiles, "Vendor"));                 // 里面还有 Alpha
        Rejects("x", Path.Combine(a.InstallLocation!, "sub"));                         // 属于 Alpha
        Assert.Null(ForcedUninstall.Inspect(@"C:\no\such.exe").Target);
        Assert.Null(ForcedUninstall.Inspect("::").Target);
    }

    [Fact]
    public void Folder_inside_documents_needs_review()
    {
        using var box = new Sandbox();
        var dir = Path.Combine(box.Layout.OtherProtected[0], "Tool");
        box.MakeFile(Path.Combine(dir, "a.exe"));
        var app = Resolve(box, "Tool" + box.Id, dir).App!;
        Assert.Equal(Confidence.Low, box.Scanner.Scan(app, []).Single(i => i.Kind == LeftoverKind.Folder).Confidence);
    }
}
