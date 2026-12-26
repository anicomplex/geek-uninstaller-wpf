using System.Text.RegularExpressions;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

public sealed class RogueRuleSet
{
    public string Version { get; init; } = "";
    public List<RogueRule> Rules { get; init; } = [];

    public static RogueRuleSet Parse(string json)
    {
        var root = JsonText.Parse(json);
        return new RogueRuleSet
        {
            Version = root.String("version", ""),
            Rules = root.Objects("rules").Select(r => new RogueRule
            {
                Id = r.String("id"),
                Name = r.String("name"),
                Level = r.Enum("level", RogueLevel.Rogue),
                Category = r.String("category", ""),
                Reason = r.String("reason", ""),
                Evidence = r.String("evidence", ""),
                Source = r.String("source", ""),
                Names = r.Strings("names"),
                Except = r.Strings("except"),
                Publishers = r.Strings("publishers"),
                Files = r.Strings("files"),
                Services = r.Strings("services"),
                Folders = r.Strings("folders"),
            }).ToList(),
        };
    }

    public static RogueRuleSet LoadBuiltIn()
    {
        using var stream = typeof(RogueRuleSet).Assembly.GetManifestResourceStream("rogue-rules.json")!;
        using var reader = new StreamReader(stream);
        return Parse(reader.ReadToEnd());
    }

    /// <summary>内置规则加上用户自定义规则；Id 相同时以用户规则为准。</summary>
    public static (RogueRuleSet Rules, string? Error) LoadAll(string userFile)
    {
        var builtIn = LoadBuiltIn();
        if (!File.Exists(userFile)) return (builtIn, null);
        try
        {
            var user = Parse(File.ReadAllText(userFile));
            var ids = user.Rules.Select(r => r.Id).ToHashSet(StringComparer.OrdinalIgnoreCase);
            return (new RogueRuleSet { Version = builtIn.Version, Rules = [.. builtIn.Rules.Where(r => !ids.Contains(r.Id)), .. user.Rules] }, null);
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
        {
            return (builtIn, $"自定义规则无法读取，仅使用内置规则：{e.Message}");
        }
    }

    public static string UserTemplate => JsonText.Write(new (string, object?)[]
    {
        ("version", "user"),
        ("rules", new object[]
        {
            new (string, object?)[]
            {
                ("id", "my-example"),
                ("name", "示例规则"),
                ("level", nameof(RogueLevel.Rogue)),
                ("category", "自定义"),
                ("reason", "把 names 改成要识别的软件名，支持 * 通配"),
                ("names", new[] { "这里填写软件名*" }),
                ("except", Array.Empty<string>()),
                ("publishers", Array.Empty<string>()),
                ("files", Array.Empty<string>()),
                ("services", Array.Empty<string>()),
                ("folders", Array.Empty<string>()),
            },
        }),
    });
}

/// <summary>按规则库匹配已安装程序、运行中的进程、自启动项和安装目录。</summary>
public sealed class RogueDetector(SystemLayout layout, SafetyGuard guard, RogueRuleSet rules)
{
    public static readonly RogueRule ShortcutHijackRule = new()
    {
        Id = "shortcut-hijack", Name = "浏览器快捷方式劫持", Category = "主页劫持",
        Reason = "浏览器快捷方式里被加入了网址，每次打开都会跳到推广页。清理时只去掉网址，不会删除快捷方式。",
    };

    public static bool Wildcard(string pattern, string text) =>
        text.Length > 0 && Regex.IsMatch(text.Trim(), "^" + Regex.Escape(pattern).Replace(@"\*", ".*") + "$",
            RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.Singleline);

    public static bool Matches(RogueRule rule, InstalledApp app) =>
        !rule.Except.Any(p => Wildcard(p, app.Name))
        && (rule.Names.Any(p => Wildcard(p, app.Name)) || rule.Publishers.Any(p => Wildcard(p, app.Publisher)));

    public List<RogueFinding> Scan(IReadOnlyCollection<InstalledApp> apps, IReadOnlyCollection<string> ignoredKeys, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        progress?.Report("正在读取进程与自启动项…");
        var processes = ProcessService.GetProcesses();
        var autoStarts = PersistenceScanner.Scan(layout);
        return Scan(apps, processes, autoStarts, ignoredKeys, progress, ct);
    }

    internal List<RogueFinding> Scan(IReadOnlyCollection<InstalledApp> apps, IReadOnlyCollection<RunningProcess> processes,
        IReadOnlyCollection<AutoStartEntry> autoStarts, IReadOnlyCollection<string> ignoredKeys, IProgress<string>? progress, CancellationToken ct)
    {
        var findings = new List<RogueFinding>();
        var claimed = new HashSet<string>();
        foreach (var rule in rules.Rules)
        {
            ct.ThrowIfCancellationRequested();
            progress?.Report($"正在检查：{rule.Name}");

            // 一个程序只归到第一条命中的规则。
            var matched = apps.Where(a => !claimed.Contains(a.Id) && Matches(rule, a)).ToList();
            foreach (var app in matched) claimed.Add(app.Id);

            var folders = ExpandFolders(rule).Where(f => Directory.Exists(f) && guard.CanDeleteFolder(f)
                && !apps.Any(a => !matched.Contains(a) && a.InstallLocation is { } dir && PathUtil.SameOrInside(dir, f))).ToList();

            bool Belongs(string file) =>
                rule.Files.Contains(Compat.FileName(file), StringComparer.OrdinalIgnoreCase) || folders.Any(f => PathUtil.IsInside(file, f));

            var traces = folders.Select(f => new LeftoverItem
            {
                Kind = LeftoverKind.Folder, Path = f, Confidence = Confidence.High, Reason = "已知安装目录", AppName = rule.Name, SizeBytes = PathUtil.GetDirectorySize(f, ct),
            }).ToList();
            traces.AddRange(autoStarts
                .Where(e => !PathUtil.IsInside(e.Executable, layout.Windows)
                            && (Belongs(e.Executable) || e.Kind == LeftoverKind.Service && rule.Services.Any(s => Wildcard(s, e.Name))))
                .Select(e => e.ToItem(Confidence.High, $"自启动：{e.Executable}", rule.Name)));

            var running = processes.Where(p => !PathUtil.IsInside(p.Path, layout.Windows) && Belongs(p.Path)).Select(p => p.Path)
                .Distinct(StringComparer.OrdinalIgnoreCase).ToList();

            for (var i = 0; i < matched.Count; i++)
                findings.Add(new RogueFinding { Rule = rule, App = matched[i], Traces = i == matched.Count - 1 ? traces : [], RunningProcesses = i == matched.Count - 1 ? running : [] });
            if (matched.Count == 0 && traces.Count > 0)
                findings.Add(new RogueFinding
                {
                    Rule = rule, Traces = traces, RunningProcesses = running,
                    IsWeak = folders.Count == 0 && !traces.Any(t => t.Kind == LeftoverKind.Service && rule.Services.Any(s => Wildcard(s, t.Path))),
                });
        }

        progress?.Report("正在检查浏览器快捷方式…");
        var hijacked = BrowserShortcutScanner.Scan(layout);
        if (hijacked.Count > 0) findings.Add(new RogueFinding { Rule = ShortcutHijackRule, Traces = hijacked });

        return findings.Where(f => !ignoredKeys.Contains(f.Key)).OrderByDescending(f => f.CheckedByDefault).ThenBy(f => f.Title, StringComparer.CurrentCulture).ToList();
    }

    private IEnumerable<string> ExpandFolders(RogueRule rule)
    {
        foreach (var folder in rule.Folders)
        {
            if (folder.StartsWith("{PF}", StringComparison.OrdinalIgnoreCase))
            {
                foreach (var pf in new[] { layout.ProgramFiles, layout.ProgramFilesX86 }.Distinct(StringComparer.OrdinalIgnoreCase))
                    if (PathUtil.Normalize(pf + folder[4..]) is { } p) yield return p;
            }
            else
            {
                var text = folder.Replace("%APPDATA%", layout.Roaming, StringComparison.OrdinalIgnoreCase)
                    .Replace("%LOCALAPPDATA%", layout.Local, StringComparison.OrdinalIgnoreCase)
                    .Replace("%ProgramData%", layout.ProgramData, StringComparison.OrdinalIgnoreCase);
                if (PathUtil.Normalize(text) is { } p) yield return p;
            }
        }
    }
}
