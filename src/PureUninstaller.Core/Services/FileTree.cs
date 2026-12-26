namespace PureUninstaller.Core.Services;

/// <summary>目录遍历：跳过无权限的目录，默认不进入目录联接和符号链接。</summary>
public static class FileTree
{
    public static bool IsLink(FileSystemInfo info) => (info.Attributes & FileAttributes.ReparsePoint) != 0;

    /// <summary>只列一层。无法读取时返回空。</summary>
    public static IReadOnlyList<FileSystemInfo> Children(string path)
    {
        try { return Directory.Exists(path) ? new DirectoryInfo(path).GetFileSystemInfos() : []; }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException) { return []; }
    }

    public static IEnumerable<DirectoryInfo> Directories(string path) => Children(path).OfType<DirectoryInfo>();

    /// <summary>递归列出全部文件与文件夹。链接本身会列出（<paramref name="includeLinks"/>），但不会进入。</summary>
    public static IEnumerable<FileSystemInfo> Walk(string path, bool includeLinks = false, int maxDepth = int.MaxValue)
    {
        var stack = new Stack<(string Path, int Depth)>();
        stack.Push((path, 0));
        while (stack.Count > 0)
        {
            var (current, depth) = stack.Pop();
            foreach (var child in Children(current))
            {
                var link = IsLink(child);
                if (!link || includeLinks) yield return child;
                if (!link && depth < maxDepth && child is DirectoryInfo) stack.Push((child.FullName, depth + 1));
            }
        }
    }
}
