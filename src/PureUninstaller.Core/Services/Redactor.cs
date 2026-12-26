using System.Security.Principal;
using System.Text.RegularExpressions;

namespace PureUninstaller.Core.Services;

/// <summary>去掉报告里能认出个人身份的内容：用户名、电脑名、账户 SID、邮箱、QQ 号和微信号。</summary>
public sealed class Redactor
{
    private static readonly Regex Sid = new(@"S-1-(5-21|12-1)(-\d+){3,}", RegexOptions.Compiled);
    private static readonly Regex Email = new(@"[\w.+-]+@[\w-]+(\.[\w-]+)+", RegexOptions.Compiled);
    // QQ 和微信用账号给接收文件夹命名：Tencent\12345678\FileRecv、Tencent Files\12345678、xwechat_files\wxid_abc_1234
    private static readonly Regex Qq = new(@"(?<=\\Tencent(?: Files)?\\)\d{5,12}(?!\d)|(?<=\\)\d{5,12}(?=\\FileRecv\b)", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex Wechat = new(@"\bwxid_\w+|(?<=\\(?:WeChat Files|xwechat_files)\\)(?!All Users\b|all_users\b|Applet\b|Backup\b)[^\\/:*?""<>|\r\n]+", RegexOptions.Compiled | RegexOptions.IgnoreCase);
    private static readonly Regex OtherProfile = new(@"(?<=\\Users\\)(?!Public\b|Default\b|All Users\b)[^\\/:*?""<>|\r\n]+(?=[\\""]|$)", RegexOptions.Compiled | RegexOptions.IgnoreCase | RegexOptions.Multiline);
    private static readonly HashSet<string> NotPersonal = new(StringComparer.OrdinalIgnoreCase) { "admin", "administrator", "user", "users", "root", "system", "windows", "public", "default", "test", "desktop", "home" };

    private readonly string _profile;
    private readonly List<(Regex Pattern, string Text)> _names = [];

    public Redactor(string profile, string userName, string machineName)
    {
        _profile = profile.TrimEnd('\\');
        // 配置文件夹名可能和用户名不同（例如截断后的微软账户名）。
        Add(userName, "<用户名>");
        Add(Compat.FileName(_profile), "<用户名>");
        Add(machineName, "<电脑名>");
    }

    public static Redactor Current { get; } = new(SystemLayout.Current.UserProfile, Environment.UserName, Environment.MachineName);

    private void Add(string name, string text)
    {
        // 太短或很常见的名字全文替换会把报告改得没法读；路径里的用户名另有规则处理。
        var cjk = name.Any(c => c >= 0x2E80);
        if (name.Length < (cjk ? 2 : 3) || NotPersonal.Contains(name)) return;
        _names.Add((new Regex($@"(?<![\p{{L}}\d_]){Regex.Escape(name)}(?![\p{{L}}\d_])", RegexOptions.IgnoreCase), text));
    }

    public string Clean(string? text)
    {
        if (string.IsNullOrEmpty(text)) return "";
        if (_profile.Length > 3)
        {
            text = Regex.Replace(text, Regex.Escape(_profile) + @"(?![^\\/\s""'<>|:,;)\]])", "%USERPROFILE%", RegexOptions.IgnoreCase);
            text = Regex.Replace(text, Regex.Escape(_profile.Replace('\\', '/')) + @"(?![^\\/\s""'<>|:,;)\]])", "%USERPROFILE%", RegexOptions.IgnoreCase);
        }
        text = OtherProfile.Replace(text, "<用户>");
        text = Sid.Replace(text, "<SID>");
        text = Qq.Replace(text, "<QQ号>");
        text = Wechat.Replace(text, "<微信号>");
        text = Email.Replace(text, "<邮箱>");
        foreach (var (pattern, replacement) in _names) text = pattern.Replace(text, replacement);
        return text;
    }
}
