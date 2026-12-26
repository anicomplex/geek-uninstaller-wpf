namespace PureUninstaller.Core.Models;

public enum LeftoverKind { Folder, File, RegistryKey, RegistryValue, Service, ScheduledTask, ShortcutArguments }

public enum Confidence
{
    /// <summary>仅名称相近，需要用户判断，默认不勾选。</summary>
    Low,
    /// <summary>可以确定属于该程序，默认勾选。</summary>
    High,
}

public sealed record LeftoverItem
{
    public required LeftoverKind Kind { get; init; }
    /// <summary>文件路径、服务名、任务名或注册表项的可读路径。</summary>
    public required string Path { get; init; }
    public RegistryKeyRef? Key { get; init; }
    public string? ValueName { get; init; }
    public Confidence Confidence { get; init; }
    public string Reason { get; init; } = "";
    public string AppName { get; init; } = "";
    public long SizeBytes { get; init; }

    /// <summary>去重用的标识。</summary>
    public string Identity => $"{Kind}|{Path}|{ValueName}".ToLowerInvariant();
}

public enum RemovalStatus { Deleted, PendingReboot, AlreadyGone, Failed, Refused }

public sealed record RemovalResult(LeftoverItem Item, RemovalStatus Status, string Message = "")
{
    public bool Ok => Status is not (RemovalStatus.Failed or RemovalStatus.Refused);
}
