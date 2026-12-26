using System.Text.RegularExpressions;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>检测被追加了推广网址的浏览器快捷方式（主页劫持最常见的手法）。</summary>
public static partial class BrowserShortcutScanner
{
    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "iexplore.exe", "opera.exe", "brave.exe", "vivaldi.exe",
        "360se.exe", "360chrome.exe", "360chromex.exe", "qqbrowser.exe", "sogouexplorer.exe", "launcher.exe", "maxthon.exe",
    };

    [GeneratedRegex(@"(?<=^|\s)""?(?:https?://|www\.)[^\s""]+""?(?=\s|$)", RegexOptions.IgnoreCase)]
    private static partial Regex Url();

    public static bool IsHijacked(string target, string arguments) =>
        Browsers.Contains(Path.GetFileName(target)) && Url().IsMatch(arguments);

    public static string StripUrls(string arguments) => Regex.Replace(Url().Replace(arguments, " "), @"\s{2,}", " ").Trim();

    public static List<LeftoverItem> Scan(SystemLayout layout) => ShellLink.RunSta(() =>
        LeftoverScanner.EnumerateShortcuts(layout)
            .Select(ShellLink.Read).OfType<ShortcutInfo>()
            .Where(l => IsHijacked(l.Target, l.Arguments))
            .Select(l => new LeftoverItem
            {
                Kind = LeftoverKind.ShortcutArguments, Path = l.Path, Confidence = Confidence.High,
                Reason = $"启动参数被加入网址：{Url().Match(l.Arguments).Value.Trim('"')}", AppName = "浏览器快捷方式劫持",
            }).ToList());
}
