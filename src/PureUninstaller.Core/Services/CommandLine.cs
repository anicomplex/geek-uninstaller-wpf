using System.Text.RegularExpressions;

namespace PureUninstaller.Core.Services;

public sealed record CommandLine(string FileName, string Arguments)
{
    private static readonly string[] SystemTools = ["msiexec", "rundll32", "cmd", "regsvr32", "powershell"];

    private static readonly Regex ExecutablePrefix = new(
        @"^(?<file>.+?\.(?:exe|com|bat|cmd|msi))(?=\s|$|,)(?<args>.*)$",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    /// <summary>
    /// 解析卸载命令。很多安装包写入的路径带空格却没有加引号，
    /// 这里优先取真实存在的可执行文件，避免落到 C:\Program.exe 之类的歧义路径。
    /// </summary>
    public static CommandLine? Parse(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = Environment.ExpandEnvironmentVariables(raw.Trim().Trim('\0'));

        if (text.StartsWith('"'))
        {
            var end = text.IndexOf('"', 1);
            if (end <= 1) return Parse(text.Trim('"'));
            return Create(text[1..end], text[(end + 1)..]);
        }

        // 依次尝试每个可能的分割点，优先选择实际存在的文件。
        var firstMatch = (Match?)null;
        for (var m = ExecutablePrefix.Match(text); m.Success;)
        {
            firstMatch ??= m;
            var file = m.Groups["file"].Value;
            if (System.IO.Path.IsPathFullyQualified(file) && File.Exists(file))
                return Create(file, m.Groups["args"].Value);

            // 从当前匹配结尾之后继续寻找更长的前缀。
            var next = Regex.Match(text[file.Length..], @"^.+?\.(?:exe|com|bat|cmd|msi)(?=\s|$|,)",
                RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
            if (!next.Success) break;
            var longer = file + next.Value;
            if (System.IO.Path.IsPathFullyQualified(longer) && File.Exists(longer))
                return Create(longer, text[longer.Length..]);
            break;
        }

        if (firstMatch is not null)
            return Create(firstMatch.Groups["file"].Value, firstMatch.Groups["args"].Value);

        var space = text.IndexOf(' ');
        return space < 0 ? Create(text, "") : Create(text[..space], text[space..]);
    }

    private static CommandLine Create(string file, string args)
    {
        file = file.Trim();
        // 裸文件名一律解析到 System32，不走搜索路径，防止被同名程序劫持。
        if (!file.Contains('\\') && !file.Contains('/'))
        {
            var stem = System.IO.Path.GetFileNameWithoutExtension(file).ToLowerInvariant();
            if (stem == "powershell")
                file = System.IO.Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
            else if (SystemTools.Contains(stem))
                file = System.IO.Path.Combine(Environment.SystemDirectory, stem + ".exe");
        }
        return new CommandLine(file, args.Trim());
    }

    /// <summary>从 DisplayIcon（形如 <c>C:\a\b.exe,0</c>）中取出文件路径与图标索引。</summary>
    public static (string Path, int Index)? ParseIcon(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return null;
        var text = Environment.ExpandEnvironmentVariables(raw.Trim()).Replace("\"", "");
        var index = 0;
        var comma = text.LastIndexOf(',');
        if (comma > 0 && int.TryParse(text[(comma + 1)..].Trim(), out var parsed))
        {
            index = parsed;
            text = text[..comma];
        }
        text = text.Trim();
        return text.Length == 0 ? null : (text, index);
    }

    public bool FileIs(string name) =>
        string.Equals(System.IO.Path.GetFileName(FileName), name, StringComparison.OrdinalIgnoreCase);

    public override string ToString() => Arguments.Length == 0 ? $"\"{FileName}\"" : $"\"{FileName}\" {Arguments}";
}
