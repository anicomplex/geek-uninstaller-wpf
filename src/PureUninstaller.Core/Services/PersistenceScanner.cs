using System.Xml;
using System.Xml.Linq;
using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>一个会自动启动的条目：服务、计划任务或启动项。</summary>
public sealed record AutoStartEntry(LeftoverKind Kind, string Name, string Executable, RegistryKeyRef? Key, string? ValueName, string? ExtraFile = null, string Command = "")
{
    public string DisplayPath => Kind == LeftoverKind.RegistryValue ? $@"{Key}\{ValueName}" : Name;

    public LeftoverItem ToItem(Confidence confidence, string reason, string appName) => new()
    {
        Kind = Kind,
        Path = Kind == LeftoverKind.RegistryValue ? Key!.ToString() : Name,
        Key = Key,
        ValueName = ValueName,
        Confidence = confidence,
        Reason = reason,
        AppName = appName,
    };
}

public static class PersistenceScanner
{
    private const string Cv = @"Microsoft\Windows\CurrentVersion";

    public static List<AutoStartEntry> Scan(SystemLayout layout)
    {
        var list = new List<AutoStartEntry>();
        list.AddRange(RunEntries());
        list.AddRange(Services());
        list.AddRange(ScheduledTasks(layout.TasksFolder));
        return list;
    }

    private static IEnumerable<AutoStartEntry> RunEntries()
    {
        foreach (var hive in new[] { RegistryHive.CurrentUser, RegistryHive.LocalMachine })
        foreach (var prefix in new[] { @"SOFTWARE\", @"SOFTWARE\WOW6432Node\" })
        foreach (var leaf in new[] { "Run", "RunOnce" })
        {
            var keyRef = new RegistryKeyRef(hive, $@"{prefix}{Cv}\{leaf}");
            using var key = keyRef.Open();
            if (key is null) continue;
            foreach (var name in key.GetValueNames())
            {
                if (name.Length > 0 && key.GetValue(name) is string text && CommandLine.Parse(text) is { } cmd)
                    yield return new AutoStartEntry(LeftoverKind.RegistryValue, name, ResolveHost(cmd), keyRef, name, Command: text);
            }
        }
    }

    private static IEnumerable<AutoStartEntry> Services()
    {
        var root = new RegistryKeyRef(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services");
        using var services = root.Open();
        if (services is null) yield break;
        foreach (var name in services.GetSubKeyNames())
        {
            AutoStartEntry? entry = null;
            try
            {
                using var key = services.OpenSubKey(name);
                // 只处理用户态服务。驱动（Type 1/2/8）可能挂在过滤栈上，贸然删除会导致无法开机。
                if (key?.GetValue("Type") is int type && (type & 0x30) != 0 && (type & 0x0F) == 0
                    && key.GetValue("ImagePath") is string image && CommandLine.Parse(FixServicePath(image)) is { } cmd)
                {
                    var exe = cmd.FileName;
                    if (Compat.FileName(exe).Equals("svchost.exe", StringComparison.OrdinalIgnoreCase))
                    {
                        using var parameters = key.OpenSubKey("Parameters");
                        exe = (parameters?.GetValue("ServiceDll") ?? key.GetValue("ServiceDll")) as string ?? exe;
                    }
                    entry = new AutoStartEntry(LeftoverKind.Service, name, Environment.ExpandEnvironmentVariables(exe),
                        new RegistryKeyRef(root.Hive, $@"{root.Path}\{name}"), null, Command: image);
                }
            }
            catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { }
            if (entry is not null) yield return entry;
        }
    }

    private static string FixServicePath(string path)
    {
        if (path.StartsWith(@"\??\")) path = path[4..];
        if (path.StartsWith(@"\SystemRoot\", StringComparison.OrdinalIgnoreCase)) path = @"%SystemRoot%\" + path[12..];
        if (path.StartsWith(@"system32\", StringComparison.OrdinalIgnoreCase)) path = @"%SystemRoot%\" + path;
        return path;
    }

    internal static IEnumerable<AutoStartEntry> ScheduledTasks(string tasksFolder)
    {
        if (!Directory.Exists(tasksFolder)) yield break;
        foreach (var file in FileTree.Walk(tasksFolder).OfType<FileInfo>().Select(f => f.FullName))
        {
            var name = file[tasksFolder.TrimEnd('\\').Length..];
            if (name.StartsWith(@"\Microsoft\", StringComparison.OrdinalIgnoreCase)) continue;
            string? exe = null;
            var command = "";
            try
            {
                using var reader = XmlReader.Create(file, new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                exe = XDocument.Load(reader).Descendants()
                    .Where(e => e.Name.LocalName == "Exec")
                    .Select(e => (
                        File: e.Elements().FirstOrDefault(c => c.Name.LocalName == "Command")?.Value,
                        Args: e.Elements().FirstOrDefault(c => c.Name.LocalName == "Arguments")?.Value))
                    .Where(e => !string.IsNullOrWhiteSpace(e.File))
                    .Select(e =>
                    {
                        command = $"{e.File!.Trim()} {e.Args}".Trim();
                        return ResolveHost(new CommandLine(Environment.ExpandEnvironmentVariables(e.File!.Trim().Trim('"')), e.Args ?? ""));
                    })
                    .FirstOrDefault();
            }
            catch (Exception e) when (e is XmlException or IOException or UnauthorizedAccessException) { }
            if (exe is not null) yield return new AutoStartEntry(LeftoverKind.ScheduledTask, name, exe, null, null, file, command);
        }
    }

    /// <summary>通过 rundll32 / cmd 间接启动时，取真正的目标文件。</summary>
    internal static string ResolveHost(CommandLine cmd)
    {
        if (cmd.FileIs("rundll32.exe") && cmd.Arguments.Length > 0)
        {
            var arg = cmd.Arguments;
            var target = arg.StartsWith('"') && arg.IndexOf('"', 1) is > 1 and var end ? arg[1..end] : arg.Split(',')[0];
            return Environment.ExpandEnvironmentVariables(target.Trim());
        }
        return cmd.FileName;
    }
}
