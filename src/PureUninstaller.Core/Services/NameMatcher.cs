using System.Text;
using System.Text.RegularExpressions;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>把程序名、厂商名归一化，用来和文件夹名、注册表键名比较。只做相等比较，不做模糊包含。</summary>
public static partial class NameMatcher
{
    [GeneratedRegex(@"[\(（\[【].*?[\)）\]】]")]
    private static partial Regex Bracketed();

    [GeneratedRegex(@"(?<![\p{L}\d])v?\d+(\.\d+)+[a-z]?\d*(?![\p{L}\d])|(?<![\p{L}\d])(x64|x86|x32|64[- ]?bit|32[- ]?bit|64位|32位|win64|win32|amd64|arm64|version|版本|zh-cn|en-us|build)(?![\p{L}\d])", RegexOptions.IgnoreCase)]
    private static partial Regex Noise();

    [GeneratedRegex(@"\b(incorporated|inc|llc|ltd|limited|corporation|corp|company|co|gmbh|s\.?r\.?o|a\.?s|b\.?v|pty|foundation|team|software|technologies|technology)\b\.?|股份有限公司|有限责任公司|有限公司|科技|网络|技术|信息|软件", RegexOptions.IgnoreCase)]
    private static partial Regex CompanySuffix();

    /// <summary>太常见的名字，用来匹配必然误伤。</summary>
    private static readonly HashSet<string> Generic = new(StringComparer.Ordinal)
    {
        "app", "apps", "application", "bin", "client", "common", "commonfiles", "config", "core", "data", "desktop",
        "driver", "drivers", "files", "game", "games", "help", "helper", "install", "installer", "launcher", "lib", "local",
        "main", "microsoft", "music", "player", "plugin", "plugins", "program", "programs", "programfiles", "resources",
        "roaming", "sdk", "service", "services", "setup", "shared", "software", "start", "system", "temp", "test", "tool",
        "tools", "uninst", "uninstall", "unins000", "update", "updater", "user", "users", "video", "web", "windows",
        "google", "adobe", "intel", "nvidia", "amd", "apple", "java", "python", "packages", "cache", "logs", "x64", "x86",
        "软件", "程序", "工具", "游戏", "安装", "卸载", "帮助", "更新", "助手", "客户端", "浏览器", "桌面", "音乐", "视频", "输入法", "播放器",
    };

    public static string Normalize(string? name)
    {
        if (string.IsNullOrWhiteSpace(name)) return "";
        var text = name.Normalize(NormalizationForm.FormKC);
        text = Bracketed().Replace(text, " ");
        text = Noise().Replace(text, " ");
        var sb = new StringBuilder(text.Length);
        foreach (var c in text)
            if (char.IsLetterOrDigit(c) || c is '+' or '#') sb.Append(char.ToLowerInvariant(c));
        return sb.ToString();
    }

    public static string NormalizePublisher(string? publisher) =>
        string.IsNullOrWhiteSpace(publisher) ? "" : Normalize(CompanySuffix().Replace(publisher, " "));

    public static bool IsUsable(string normalized)
    {
        if (normalized.Length == 0 || Generic.Contains(normalized) || normalized.All(char.IsDigit)) return false;
        var cjk = normalized.Any(c => c >= 0x2E80);
        return normalized.Length >= (cjk ? 2 : 3);
    }

    /// <summary>该程序可信的名字集合（产品名、注册表键名）。</summary>
    public static HashSet<string> StrongNames(InstalledApp app)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? s)
        {
            var n = Normalize(s);
            if (IsUsable(n)) set.Add(n);
        }

        Add(app.Name);
        var key = app.KeyName;
        if (key.Length > 0 && !Guid.TryParse(key.Trim('{', '}'), out _) && !key.StartsWith('{'))
            Add(key.EndsWith("_is1", StringComparison.OrdinalIgnoreCase) ? key[..^4] : key);

        // “厂商 + 产品”形式的名称，去掉厂商前缀后也算产品名。
        var publisher = NormalizePublisher(app.Publisher);
        var name = Normalize(app.Name);
        if (publisher.Length >= 3 && name.StartsWith(publisher, StringComparison.Ordinal))
        {
            var rest = name[publisher.Length..];
            if (rest.Length >= 4 && IsUsable(rest)) set.Add(rest);
        }
        return set;
    }

    /// <summary>较弱的名字集合（安装目录名、主程序名），只用于低置信度候选。</summary>
    public static HashSet<string> WeakNames(InstalledApp app, string? installDirectory)
    {
        var set = new HashSet<string>(StringComparer.Ordinal);
        void Add(string? s)
        {
            var n = Normalize(s);
            if (IsUsable(n)) set.Add(n);
        }

        if (installDirectory is not null) Add(Path.GetFileName(installDirectory));
        if (CommandLine.ParseIcon(app.DisplayIcon) is { } icon
            && icon.Path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            && !Path.GetFileName(icon.Path).StartsWith("unins", StringComparison.OrdinalIgnoreCase))
            Add(Path.GetFileNameWithoutExtension(icon.Path));
        set.ExceptWith(StrongNames(app));
        return set;
    }
}
