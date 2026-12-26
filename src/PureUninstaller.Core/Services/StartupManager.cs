using System.Globalization;
using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public enum StartupKind { Logon, Task, Service }

public sealed record StartupItem
{
    public required StartupKind Kind { get; init; }
    public required string Name { get; init; }
    /// <summary>登记在哪里：注册表、启动文件夹、任务路径或服务名。</summary>
    public required string Location { get; init; }
    public required string Executable { get; init; }
    public string Command { get; init; } = "";
    public bool IsEnabled { get; init; }
    /// <summary>何时启动。</summary>
    public string When { get; init; } = "";
    public string Description { get; init; } = "";
    public string Company { get; init; } = "";
    /// <summary>指向的文件已经不存在。</summary>
    public bool IsBroken { get; init; }
    public InstalledApp? App { get; init; }
    /// <summary>对应的可删除项，用来移除失效的登记。</summary>
    public required LeftoverItem Entry { get; init; }
    internal RegistryKeyRef? Approval { get; init; }
    internal string ApprovalName { get; init; } = "";
}

/// <summary>
/// 查看和开关第三方启动项。登录启动项使用与任务管理器相同的开关，计划任务和服务使用系统自带的启停设置，
/// 都不删除原有登记，可以随时重新打开。
/// </summary>
public sealed class StartupManager(SystemLayout layout, SafetyGuard guard, string stateFile)
{
    private const string Cv = @"Microsoft\Windows\CurrentVersion";
    private const string Approved = @"SOFTWARE\" + Cv + @"\Explorer\StartupApproved\";

    /// <summary>系统自带、但常被用来运行第三方脚本的程序。由它们启动的项目不能当作系统项目忽略。</summary>
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase)
    {
        "cmd.exe", "powershell.exe", "wscript.exe", "cscript.exe", "mshta.exe", "rundll32.exe", "regsvr32.exe", "explorer.exe", "conhost.exe", "msiexec.exe", "schtasks.exe",
    };

    public static StartupManager Default { get; } = new(SystemLayout.Current, SafetyGuard.Current, AppPaths.StartupStateFile);

    public List<StartupItem> Scan(IReadOnlyCollection<InstalledApp> apps)
    {
        var locator = new AppLocator(apps, layout, guard);
        var disabled = LoadState();
        var items = new List<StartupItem>();
        foreach (var entry in PersistenceScanner.Scan(layout))
        {
            if (IsWindowsOwn(entry.Executable)) continue;
            var item = entry.Kind switch
            {
                LeftoverKind.RegistryValue => FromRun(entry),
                LeftoverKind.ScheduledTask => FromTask(entry),
                LeftoverKind.Service => FromService(entry, disabled),
                _ => null,
            };
            if (item is not null) items.Add(item);
        }
        items.AddRange(FromStartupFolders());
        return items.Select(i =>
        {
            var identity = FileIdentity.Read(i.Executable);
            return i with
            {
                Description = i.Description.Length > 0 ? i.Description : identity.Description,
                Company = identity.Company,
                App = locator.Find(i.Executable),
                IsBroken = Compat.IsPathFullyQualified(i.Executable) && !i.Executable.StartsWith(@"\\", StringComparison.Ordinal)
                           && Directory.Exists(i.Executable[..3]) && !File.Exists(i.Executable) && !Directory.Exists(i.Executable),
            };
        }).OrderBy(i => i.Kind).ThenByDescending(i => i.IsEnabled).ThenBy(i => i.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    internal bool IsWindowsOwn(string executable) =>
        (PathUtil.IsInside(executable, layout.Windows) || !Compat.IsPathFullyQualified(executable) && File.Exists(Path.Combine(layout.Windows, "System32", Compat.FileName(executable))))
        && !Hosts.Contains(Compat.FileName(executable));

    // ---- 登录启动 ----

    private static StartupItem? FromRun(AutoStartEntry entry)
    {
        var path = entry.Key!.Path;
        // RunOnce 只运行一次，HKCU 下的 WOW6432Node 不会被系统执行。
        if (!path.EndsWith(@"\Run", StringComparison.OrdinalIgnoreCase)) return null;
        var wow = path.Contains("WOW6432Node", StringComparison.OrdinalIgnoreCase);
        if (wow && entry.Key.Hive == RegistryHive.CurrentUser) return null;
        var approval = new RegistryKeyRef(entry.Key.Hive, Approved + (wow ? "Run32" : "Run"));
        return new StartupItem
        {
            Kind = StartupKind.Logon, Name = entry.Name, Location = entry.Key.ToString(), Executable = entry.Executable, Command = entry.Command,
            When = "登录时", IsEnabled = IsApproved(approval, entry.Name), Approval = approval, ApprovalName = entry.Name,
            Entry = entry.ToItem(Confidence.High, "启动项", entry.Name),
        };
    }

    private IEnumerable<StartupItem> FromStartupFolders()
    {
        foreach (var (menu, hive) in new[] { (layout.UserStartMenu, RegistryHive.CurrentUser), (layout.CommonStartMenu, RegistryHive.LocalMachine) })
        {
            if (menu.Length == 0) continue;
            var approval = new RegistryKeyRef(hive, Approved + "StartupFolder");
            foreach (var file in FileTree.Children(Path.Combine(menu, "Programs", "Startup")).OfType<FileInfo>().Where(f => !f.Name.Equals("desktop.ini", StringComparison.OrdinalIgnoreCase)))
            {
                var link = file.Extension.Equals(".lnk", StringComparison.OrdinalIgnoreCase) ? ShellLink.RunSta(() => ShellLink.Read(file.FullName)) : null;
                var name = Compat.FileStem(file.Name);
                yield return new StartupItem
                {
                    Kind = StartupKind.Logon, Name = name, Location = file.FullName, Executable = link?.Target is { Length: > 0 } target ? target : file.FullName,
                    Command = link is null ? file.FullName : $"{link.Target} {link.Arguments}".Trim(),
                    When = "登录时", IsEnabled = IsApproved(approval, file.Name), Approval = approval, ApprovalName = file.Name,
                    Entry = new LeftoverItem { Kind = LeftoverKind.File, Path = file.FullName, Confidence = Confidence.High, Reason = "启动项", AppName = name },
                };
            }
        }
    }

    /// <summary>首字节的最低位为 1 表示已停用，没有记录表示启用。</summary>
    private static bool IsApproved(RegistryKeyRef approval, string name)
    {
        using var key = approval.Open();
        return key?.GetValue(name) is not byte[] { Length: > 0 } data || (data[0] & 1) == 0;
    }

    private static void SetApproved(RegistryKeyRef approval, string name, bool enabled)
    {
        var data = new byte[12];
        data[0] = (byte)(enabled ? 2 : 3);
        if (!enabled) BitConverter.GetBytes(DateTime.UtcNow.ToFileTimeUtc()).CopyTo(data, 4);
        using var root = RegistryKey.OpenBaseKey(approval.Hive, RegistryView.Registry64);
        using var key = root.CreateSubKey(approval.Path);
        key.SetValue(name, data, RegistryValueKind.Binary);
    }

    // ---- 计划任务 ----

    private static StartupItem? FromTask(AutoStartEntry entry) => ReadTask(entry.ExtraFile!) is not var (enabled, when) ? null : new StartupItem
    {
        Kind = StartupKind.Task, Name = Compat.FileName(entry.Name), Location = entry.Name, Executable = entry.Executable, Command = entry.Command,
        IsEnabled = enabled, When = when, Entry = entry.ToItem(Confidence.High, "启动项", entry.Name),
    };

    internal static (bool Enabled, string When)? ReadTask(string file)
    {
        try
        {
            using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
            var root = XDocument.Load(reader).Root!;
            XElement? Child(XElement? parent, string name) => parent?.Elements().FirstOrDefault(e => e.Name.LocalName == name);
            static bool IsOn(XElement? e) => e is null || !e.Value.Trim().Equals("false", StringComparison.OrdinalIgnoreCase) && e.Value.Trim() != "0";
            var when = (Child(root, "Triggers")?.Elements() ?? []).Where(t => IsOn(Child(t, "Enabled"))).Select(t => t.Name.LocalName switch
            {
                "LogonTrigger" => "登录时", "BootTrigger" => "开机时", "CalendarTrigger" or "TimeTrigger" => "定时",
                "IdleTrigger" => "空闲时", "EventTrigger" => "发生特定事件时", "SessionStateChangeTrigger" => "锁定或解锁时", "RegistrationTrigger" => "创建任务时", _ => "其他条件",
            }).Distinct().ToList();
            return (IsOn(Child(Child(root, "Settings"), "Enabled")), when.Count > 0 ? string.Join("、", when) : "手动");
        }
        catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException) { return null; }
    }

    // ---- 服务 ----

    private static StartupItem? FromService(AutoStartEntry entry, Dictionary<string, string> disabled)
    {
        using var key = entry.Key!.Open();
        if (key?.GetValue("Start") is not int start) return null;
        // 手动启动的服务不会自己运行；别处停用的服务也不列出，避免误开。
        if (start != 2 && !(start == 4 && disabled.ContainsKey(entry.Name))) return null;
        string Text(string name) => key.GetValue(name) is string { Length: > 0 } s && !s.StartsWith('@') ? s : "";
        return new StartupItem
        {
            Kind = StartupKind.Service, Name = Text("DisplayName") is { Length: > 0 } title ? title : entry.Name, Location = entry.Name,
            Executable = entry.Executable, Command = entry.Command, Description = Text("Description"),
            IsEnabled = start == 2, When = key.GetValue("DelayedAutostart") is 1 ? "开机后延迟启动" : "开机时",
            Entry = entry.ToItem(Confidence.High, "启动项", entry.Name),
        };
    }

    /// <summary>停用过的服务及其原来的启动方式。</summary>
    private Dictionary<string, string> LoadState()
    {
        var state = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        try
        {
            if (File.Exists(stateFile))
                foreach (var service in JsonText.Parse(File.ReadAllText(stateFile)).Objects("services")) state[service.String("name")] = service.String("start", "auto");
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { Log.Warn($"启动项记录无法读取：{e.Message}"); }
        return state;
    }

    private void SaveState(Dictionary<string, string> state)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(stateFile)!);
        File.WriteAllText(stateFile, JsonText.Write(new (string, object?)[]
        {
            ("services", state.Select(s => (object)new (string, object?)[] { ("name", s.Key), ("start", s.Value) }).ToArray()),
        }));
    }

    // ---- 开关 ----

    /// <returns>出错原因，成功时为空。</returns>
    public string SetEnabled(StartupItem item, bool enabled)
    {
        string error;
        try
        {
            error = item.Kind switch
            {
                StartupKind.Logon => SwitchLogon(item, enabled),
                StartupKind.Task => SwitchTask(item, enabled),
                _ => SwitchService(item, enabled),
            };
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException or System.ComponentModel.Win32Exception or InvalidOperationException)
        {
            error = e.Message;
        }
        var text = $"{(enabled ? "启用" : "停用")}启动项：{item.Name}（{item.Location}）";
        if (error.Length == 0) Log.Info(text);
        else Log.Warn($"{text}失败：{error}");
        return error;
    }

    private static string SwitchLogon(StartupItem item, bool enabled)
    {
        SetApproved(item.Approval!, item.ApprovalName, enabled);
        return IsApproved(item.Approval!, item.ApprovalName) == enabled ? "" : "设置没有生效";
    }

    private string SwitchTask(StartupItem item, bool enabled)
    {
        if (LeftoverRemover.TaskFile(layout, item.Location) is not { } file) return "这是 Windows 自带的任务";
        var code = SystemTool.Run("schtasks.exe", "/change", "/tn", item.Location, enabled ? "/enable" : "/disable");
        return ReadTask(file)?.Enabled == enabled ? "" : $"schtasks.exe 返回 {code.ToString(CultureInfo.InvariantCulture)}";
    }

    private string SwitchService(StartupItem item, bool enabled)
    {
        var name = item.Location;
        if (!LeftoverRemover.IsServiceName(name)) return "服务名无效";
        var state = LoadState();
        string mode;
        if (enabled) mode = state.TryGetValue(name, out var old) && old == "delayed-auto" ? old : "auto";
        else
        {
            using var key = LeftoverRemover.ServiceKey(name).Open();
            // 先记下原来的启动方式再停用，万一中途失败也能找回来。
            state[name] = key?.GetValue("DelayedAutostart") is 1 ? "delayed-auto" : "auto";
            SaveState(state);
            mode = "disabled";
        }
        var code = SystemTool.Run("sc.exe", "config", name, "start=", mode);
        using var after = LeftoverRemover.ServiceKey(name).Open();
        if (after?.GetValue("Start") is not int start || start != (enabled ? 2 : 4)) return code == 5 ? "拒绝访问，服务受到保护" : $"sc.exe 返回 {code}";
        if (enabled && state.Remove(name)) SaveState(state);
        return "";
    }
}
