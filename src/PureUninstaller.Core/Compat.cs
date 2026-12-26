// .NET Framework 4.8 缺少的一小部分 API，行为与新版 .NET 一致。
namespace PureUninstaller.Core;

internal static class Compat
{
    public static bool Contains(this string text, string value, StringComparison comparison) => text.IndexOf(value, comparison) >= 0;
    public static bool Contains(this string text, char value) => text.IndexOf(value) >= 0;
    public static bool StartsWith(this string text, char value) => text.Length > 0 && text[0] == value;
    public static bool EndsWith(this string text, char value) => text.Length > 0 && text[^1] == value;
    public static string[] Split(this string text, char separator, StringSplitOptions options) => text.Split([separator], options);

    public static string Replace(this string text, string old, string @new, StringComparison comparison)
    {
        for (var i = text.IndexOf(old, comparison); i >= 0; i = text.IndexOf(old, i + @new.Length, comparison))
            text = text.Substring(0, i) + @new + text.Substring(i + old.Length);
        return text;
    }

    public static T? MaxBy<T, TKey>(this IEnumerable<T> source, Func<T, TKey> key) where TKey : IComparable =>
        source.Aggregate(default(T), (best, x) => best is null || key(x).CompareTo(key(best)) > 0 ? x : best);

    public static bool IsBlank([System.Diagnostics.CodeAnalysis.NotNullWhen(false)] this string? text) => string.IsNullOrWhiteSpace(text);

    public static string ProcessPath { get; } = CurrentProcess(p => p.MainModule!.FileName);
    public static int ProcessId { get; } = CurrentProcess(p => p.Id);

    private static T CurrentProcess<T>(Func<System.Diagnostics.Process, T> get)
    {
        using var process = System.Diagnostics.Process.GetCurrentProcess();
        return get(process);
    }

    public static int IndexOf(this byte[] data, byte[] pattern)
    {
        for (var i = Array.IndexOf(data, pattern[0]); i >= 0 && i <= data.Length - pattern.Length; i = Array.IndexOf(data, pattern[0], i + 1))
        {
            var n = 1;
            while (n < pattern.Length && data[i + n] == pattern[n]) n++;
            if (n == pattern.Length) return i;
        }
        return -1;
    }

    // .NET Framework 的 Path.GetFileName 等方法遇到 " < > | 会抛异常，而注册表里的命令行经常含有这些字符。
    public static string FileName(string path) => path.Substring(path.LastIndexOfAny(['\\', '/', ':']) + 1);

    public static string Extension(string path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 || dot == name.Length - 1 ? "" : name.Substring(dot);
    }

    public static string FileStem(string path)
    {
        var name = FileName(path);
        var dot = name.LastIndexOf('.');
        return dot < 0 ? name : name.Substring(0, dot);
    }

    public static bool IsAsciiLetter(char c) => c is >= 'a' and <= 'z' or >= 'A' and <= 'Z';

    /// <summary>形如 <c>C:\x</c> 或 <c>\\server\x</c>，不依赖当前目录的路径。</summary>
    public static bool IsPathFullyQualified(string path) =>
        path.Length >= 3 && IsAsciiLetter(path[0]) && path[1] == ':' && path[2] is '\\' or '/' || path.StartsWith(@"\\", StringComparison.Ordinal);

    /// <summary>按 Windows 命令行规则拼接参数（ProcessStartInfo.ArgumentList 的替代）。</summary>
    public static string JoinArguments(params string[] args) => string.Join(" ", args.Select(Quote));

    private static string Quote(string arg)
    {
        if (arg.Length > 0 && arg.IndexOfAny([' ', '\t', '"']) < 0) return arg;
        var sb = new System.Text.StringBuilder("\"");
        var slashes = 0;
        foreach (var c in arg)
        {
            if (c == '\\') { slashes++; continue; }
            sb.Append('\\', c == '"' ? slashes * 2 + 1 : slashes).Append(c);
            slashes = 0;
        }
        return sb.Append('\\', slashes * 2).Append('"').ToString();
    }
}
