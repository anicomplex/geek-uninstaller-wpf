using System.Security.Principal;
using System.Text;

namespace PureUninstaller.Core.Services;

/// <summary>回收站里的一个条目。</summary>
public sealed record RecycledItem(string OriginalPath, DateTime DeletedUtc, string DataPath, string InfoPath);

/// <summary>
/// 按原路径在回收站里找回文件。每个条目由两个文件组成：$I 开头的记录原路径和删除时间，$R 开头的是内容本身。
/// </summary>
public sealed class RecycleBin(Func<IEnumerable<string>> folders)
{
    /// <summary>当前账户在各个磁盘上的回收站。</summary>
    public static RecycleBin Current { get; } = new(() =>
    {
        using var user = WindowsIdentity.GetCurrent();
        var sid = user.User?.Value ?? "";
        return DriveInfo.GetDrives().Where(d => d.DriveType is DriveType.Fixed or DriveType.Removable && d.IsReady)
            .Select(d => Path.Combine(d.Name, "$Recycle.Bin", sid)).ToList();
    });

    public List<RecycledItem> Items() => folders().SelectMany(FileTree.Children).OfType<FileInfo>()
        .Where(f => f.Name.StartsWith("$I", StringComparison.OrdinalIgnoreCase))
        .Select(Read).OfType<RecycledItem>().ToList();

    private static RecycledItem? Read(FileInfo info)
    {
        try
        {
            var data = File.ReadAllBytes(info.FullName);
            if (data.Length < 28) return null;
            var path = BitConverter.ToInt64(data, 0) switch
            {
                1 => Encoding.Unicode.GetString(data, 24, Math.Min(520, data.Length - 24)),
                2 => Encoding.Unicode.GetString(data, 28, Math.Min(Math.Max(0, BitConverter.ToInt32(data, 24)) * 2, data.Length - 28)),
                _ => "",
            };
            path = path.Split('\0')[0];
            var content = Path.Combine(info.DirectoryName!, "$R" + info.Name[2..]);
            if (path.Length == 0 || !File.Exists(content) && !Directory.Exists(content)) return null;
            return new RecycledItem(path, DateTime.FromFileTimeUtc(BitConverter.ToInt64(data, 16)), content, info.FullName);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or ArgumentException) { return null; }
    }

    /// <summary>同一路径可能被删除过多次，用删除时间区分。</summary>
    public static RecycledItem? Find(IEnumerable<RecycledItem> items, string path, DateTime beganUtc, DateTime endedUtc)
    {
        var slack = TimeSpan.FromSeconds(3);
        return items.Where(i => i.OriginalPath.Equals(path, StringComparison.OrdinalIgnoreCase) && i.DeletedUtc >= beganUtc - slack && i.DeletedUtc <= endedUtc + slack)
            .MaxBy(i => i.DeletedUtc);
    }

    public static void Restore(RecycledItem item)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(item.OriginalPath)!);
        if (Directory.Exists(item.DataPath)) Directory.Move(item.DataPath, item.OriginalPath);
        else File.Move(item.DataPath, item.OriginalPath);
        try { File.Delete(item.InfoPath); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 内容已经放回，留下的记录会被系统忽略 */ }
    }
}
