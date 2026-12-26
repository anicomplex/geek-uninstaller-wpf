namespace PureUninstaller.Core.Services;

public static class PathUtil
{
    /// <summary>规范化为不带尾部分隔符的绝对路径；不是合法的本地盘符路径时返回 null。</summary>
    public static string? Normalize(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var text = Environment.ExpandEnvironmentVariables(path.Trim().Trim('"').Trim()).Replace('/', '\\');
        if (text.Length < 3 || !char.IsAsciiLetter(text[0]) || text[1] != ':' || text[2] != '\\') return null;
        // 末尾的点和空格会被 Win32 悄悄去掉，通配符则根本不该出现在这里。
        if (text.IndexOfAny(['*', '?', '<', '>', '|']) >= 0 || text.IndexOf(':', 2) >= 0) return null;
        try
        {
            var full = Path.GetFullPath(text);
            // 8.3 短路径（PROGRA~1）展开为长路径，否则会绕过保护名单。
            if (full.Contains('~')) full = Native.NativeMethods.GetLongPath(full) ?? full;
            return full.Length <= 3 ? full : full.TrimEnd('\\');
        }
        catch (Exception e) when (e is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return null;
        }
    }

    public static bool Same(string a, string b) =>
        string.Equals(a.TrimEnd('\\'), b.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase);

    /// <summary><paramref name="child"/> 是否严格位于 <paramref name="parent"/> 之内。</summary>
    public static bool IsInside(string child, string parent) =>
        parent.Length > 0 && child.StartsWith(parent.TrimEnd('\\') + "\\", StringComparison.OrdinalIgnoreCase)
        && child.TrimEnd('\\').Length > parent.TrimEnd('\\').Length;

    public static bool SameOrInside(string child, string parent) => Same(child, parent) || IsInside(child, parent);

    private static readonly EnumerationOptions Recursive = new()
    {
        RecurseSubdirectories = true,
        IgnoreInaccessible = true,
        AttributesToSkip = FileAttributes.ReparsePoint,
    };

    public static long GetDirectorySize(string path, CancellationToken ct = default)
    {
        long total = 0;
        try
        {
            foreach (var file in new DirectoryInfo(path).EnumerateFiles("*", Recursive))
            {
                ct.ThrowIfCancellationRequested();
                try { total += file.Length; } catch (IOException) { }
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        return total;
    }

    public static string FormatSize(long bytes)
    {
        if (bytes <= 0) return "";
        string[] units = ["B", "KB", "MB", "GB", "TB"];
        double v = bytes;
        var i = 0;
        while (v >= 1024 && i < units.Length - 1) { v /= 1024; i++; }
        return v >= 100 || i == 0 ? $"{v:0} {units[i]}" : $"{v:0.0} {units[i]}";
    }
}
