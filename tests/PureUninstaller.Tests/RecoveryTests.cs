using System.Text;
using Microsoft.Win32;

namespace PureUninstaller.Tests;

public class RecoveryTests
{
    /// <summary>模拟的回收站：按真实格式写入 $I / $R 文件。</summary>
    private sealed class FakeBin(Sandbox box)
    {
        public string Folder { get; } = Directory.CreateDirectory(Path.Combine(box.Root, "Bin")).FullName;
        public RecycleBin Bin => new(() => [Folder, Path.Combine(box.Root, "missing")]);

        public void Put(string id, string original, DateTime utc, string content, int version = 2)
        {
            using (var w = new BinaryWriter(File.Create(Path.Combine(Folder, "$I" + id)), Encoding.Unicode))
            {
                w.Write((long)version);
                w.Write((long)content.Length);
                w.Write(utc.ToFileTimeUtc());
                if (version == 2) w.Write(original.Length + 1);
                w.Write(Encoding.Unicode.GetBytes(version == 2 ? original + "\0" : original.PadRight(260, '\0')));
            }
            box.MakeFile(Path.Combine(Folder, "$R" + id), content);
        }
    }

    private static RecoveryCenter Center(Sandbox box, RecycleBin? bin = null) => new(box.Layout, box.Guard, Path.Combine(box.Root, "Backup"), bin ?? new RecycleBin(() => []));

    private static RecoverySession Save(Sandbox box, params RemovedItem[] items)
    {
        var session = new RecoverySession { Folder = Directory.CreateDirectory(Path.Combine(box.Root, "Backup", "20260102-030405-678")).FullName, Items = items };
        session.Save();
        return session;
    }

    [Fact]
    public void Registry_items_go_back_exactly_as_they_were()
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id, ("text", "多行\r\n[HKEY_LOCAL_MACHINE\\x]"), ("number", 42), ("data", new byte[] { 1, 2, 255 }), ("many", new[] { "a", "b" }));
        box.MakeKey(box.Id + @"\Sub 子项", ("", "默认值"), ("path", @"C:\x\""y"""));
        var before = RegistryBackup.Export(key);
        var run = new RegistryKeyRef(RegistryHive.CurrentUser, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Run");
        using (var k = Registry.CurrentUser.CreateSubKey(run.Path)) k.SetValue(box.Id, @"""C:\a b\c.exe"" /tray");

        LeftoverItem[] items =
        [
            new() { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key, AppName = "程序甲" },
            new() { Kind = LeftoverKind.RegistryValue, Path = run.ToString(), Key = run, ValueName = box.Id, AppName = "程序甲" },
        ];
        Assert.All(box.Remover().Remove(items), r => Assert.Equal(RemovalStatus.Deleted, r.Status));
        Assert.False(key.Exists());

        var center = Center(box);
        var session = Assert.Single(center.Load());
        Assert.False(session.IsLegacy);
        Assert.Equal("程序甲", session.Items[0].Item.AppName);
        Assert.All(center.Inspect(session), i => Assert.Equal(RestoreState.Available, i.State));
        var (_, results) = center.Restore(session, session.Items);
        Assert.All(results, r => Assert.True(r.Ok, r.Message));
        Assert.Equal(before, RegistryBackup.Export(key));
        using (var k = run.Open(true))
        {
            Assert.Equal(@"""C:\a b\c.exe"" /tray", k!.GetValue(box.Id));
            k.DeleteValue(box.Id);
        }
        // 结果写回清单，不会再次提供还原。
        Assert.All(center.Inspect(center.Load()[0]), i => Assert.Equal(RestoreState.Restored, i.State));
    }

    [Fact]
    public void Existing_content_is_never_overwritten()
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id, ("v", "old"));
        box.Remover().Remove([new() { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key }]);
        box.MakeKey(box.Id, ("v", "new"));
        var center = Center(box);
        var session = center.Load()[0];
        Assert.Equal(RestoreState.Unavailable, center.Inspect(session)[0].State);
        Assert.False(center.Restore(session, session.Items).Results[0].Ok);
        using var k = key.Open();
        Assert.Equal("new", k!.GetValue("v"));
    }

    [Theory]
    [InlineData(@"[HKEY_LOCAL_MACHINE\SOFTWARE\Evil]")]
    [InlineData(@"[-HKEY_CURRENT_USER\SOFTWARE\Evil]")]
    [InlineData("")]
    public void Altered_backup_is_not_imported(string line)
    {
        using var box = new Sandbox();
        var key = box.MakeKey(box.Id, ("v", "x"));
        box.Remover().Remove([new() { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key }]);
        var center = Center(box);
        var session = center.Load()[0];
        var file = Path.Combine(session.Folder, session.Items[0].Backup);
        File.WriteAllText(file, line.Length == 0 ? "Windows Registry Editor Version 5.00\r\n" : File.ReadAllText(file) + $"\r\n{line}\r\n\"a\"=\"b\"\r\n", Encoding.Unicode);
        Assert.False(center.Restore(session, session.Items).Results[0].Ok);
        Assert.False(key.Exists());
    }

    [Theory, InlineData(1), InlineData(2)]
    public void Files_return_from_the_recycle_bin(int version)
    {
        using var box = new Sandbox();
        var bin = new FakeBin(box);
        var path = Path.Combine(box.Layout.Roaming, box.Id, "设置", "a.ini");
        var when = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        // 同一路径删除过三次，要取回对应的那一次。
        bin.Put("A.ini", path, when.AddDays(-1), "older", version);
        bin.Put("B.ini", path, when, "right", version);
        bin.Put("C.ini", path, when.AddDays(1), "newer", version);
        File.WriteAllText(Path.Combine(bin.Folder, "$IBAD"), "junk");
        var removed = new RemovedItem { Item = new() { Kind = LeftoverKind.File, Path = path }, Status = RemovalStatus.Deleted, InRecycleBin = true, BeganUtc = when.AddSeconds(-1), EndedUtc = when.AddSeconds(1) };
        Save(box, removed, removed with { Item = new() { Kind = LeftoverKind.File, Path = path + ".gone" } }, removed with { Item = new() { Kind = LeftoverKind.File, Path = path + ".hard" }, InRecycleBin = false },
            removed with { Item = new() { Kind = LeftoverKind.Folder, Path = box.Layout.ProgramFiles } });

        var center = Center(box, bin.Bin);
        var session = center.Load()[0];
        Assert.Equal([RestoreState.Available, RestoreState.Unavailable, RestoreState.Unavailable, RestoreState.Unavailable], center.Inspect(session).Select(i => i.State));
        Assert.True(center.Restore(session, [session.Items[0]]).Results[0].Ok);
        Assert.Equal("right", File.ReadAllText(path));
        Assert.Equal(2, bin.Bin.Items().Count);
    }

    [Fact]
    public void Old_backups_are_listed_and_broken_ones_skipped()
    {
        using var box = new Sandbox();
        box.MakeFile(Path.Combine(box.Root, "Backup", "20250102-030405-678", "001-x.reg"));
        box.MakeFile(Path.Combine(box.Root, "Backup", "20250102-030405-679", RecoverySession.ManifestName), "{ bad");
        var center = Center(box);
        var session = Assert.Single(center.Load());
        Assert.True(session.IsLegacy);
        Assert.Equal(new DateTime(2025, 1, 2, 3, 4, 5, 678), session.Time);
        center.Delete(session);
        Assert.Empty(center.Load());
        Assert.Throws<InvalidOperationException>(() => center.Delete(session with { Folder = box.Layout.Roaming }));
        Assert.True(Directory.Exists(box.Layout.Roaming));
    }

    [Fact]
    public void Nothing_removed_leaves_no_backup_folder()
    {
        using var box = new Sandbox();
        var remover = box.Remover();
        remover.Remove([new() { Kind = LeftoverKind.Folder, Path = box.Layout.Windows }, new() { Kind = LeftoverKind.File, Path = Path.Combine(box.Layout.Roaming, "none", "x") }]);
        Assert.Null(remover.BackupFolder);
    }
}
