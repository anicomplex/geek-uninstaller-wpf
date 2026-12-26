namespace PureUninstaller.Core.Models;

public enum RogueLevel
{
    /// <summary>以捆绑、弹窗、篡改主页等方式推广，默认勾选。</summary>
    Rogue,
    /// <summary>有正常用户群，但常被静默捆绑或难以卸干净，默认不勾选，由用户决定。</summary>
    Optional,
}

public sealed record RogueRule
{
    public required string Id { get; init; }
    public required string Name { get; init; }
    public RogueLevel Level { get; init; } = RogueLevel.Rogue;
    public string Category { get; init; } = "";
    public string Reason { get; init; } = "";
    /// <summary>判断依据：谁在哪一年报告了什么。</summary>
    public string Evidence { get; init; } = "";
    /// <summary>依据的网址。</summary>
    public string Source { get; init; } = "";
    /// <summary>程序显示名，支持 * 通配，不区分大小写，需匹配整个名称。</summary>
    public IReadOnlyList<string> Names { get; init; } = [];
    /// <summary>名称命中但属于正常软件时的例外。</summary>
    public IReadOnlyList<string> Except { get; init; } = [];
    /// <summary>厂商名，同样支持通配。</summary>
    public IReadOnlyList<string> Publishers { get; init; } = [];
    /// <summary>进程或自启动程序的文件名，需完全一致。</summary>
    public IReadOnlyList<string> Files { get; init; } = [];
    /// <summary>服务名，支持通配。</summary>
    public IReadOnlyList<string> Services { get; init; } = [];
    /// <summary>安装目录，{PF} 代表两个 Program Files。</summary>
    public IReadOnlyList<string> Folders { get; init; } = [];
}

public sealed record RogueFinding
{
    public required RogueRule Rule { get; init; }
    public InstalledApp? App { get; init; }
    public IReadOnlyList<LeftoverItem> Traces { get; init; } = [];
    public IReadOnlyList<string> RunningProcesses { get; init; } = [];
    /// <summary>只有文件名对得上，没有程序条目、安装目录或服务名佐证。文件名可能重名，不能默认勾选。</summary>
    public bool IsWeak { get; init; }
    public bool CheckedByDefault => Rule.Level == RogueLevel.Rogue && !IsWeak;
    public string Title => App?.Name ?? (Traces.All(t => t.Kind == LeftoverKind.ShortcutArguments) ? Rule.Name : $"{Rule.Name}（残留组件）");
    public string Key => App is null ? $"{Rule.Id}#traces" : $"{Rule.Id}#{App.Id}";
}
