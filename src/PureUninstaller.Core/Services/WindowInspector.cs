using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>屏幕上的一个窗口和它所属的进程。</summary>
public sealed record WindowTarget(IntPtr Handle, int ProcessId, string ProcessPath, string Title, string CommandLine);

public enum PopupOwner { Program, Windows, Browser }

/// <summary>一个窗口的来源分析。</summary>
public sealed record PopupSource
{
    public required WindowTarget Window { get; init; }
    public required PopupOwner Owner { get; init; }
    /// <summary>真正的程序文件。由 rundll32 等系统程序代为运行时，是它加载的文件。</summary>
    public required string Program { get; init; }
    public string Host { get; init; } = "";
    public FileIdentity Identity { get; init; } = new("", "");
    public InstalledApp? App { get; init; }
    /// <summary>启动它的计划任务、服务或启动项。</summary>
    public IReadOnlyList<AutoStartEntry> StartedBy { get; init; } = [];
}

public static class WindowInspector
{
    private static readonly HashSet<string> Hosts = new(StringComparer.OrdinalIgnoreCase) { "rundll32.exe", "wscript.exe", "cscript.exe", "mshta.exe", "cmd.exe", "powershell.exe", "regsvr32.exe" };

    private static readonly HashSet<string> Browsers = new(StringComparer.OrdinalIgnoreCase)
    {
        "chrome.exe", "msedge.exe", "firefox.exe", "360se.exe", "360chrome.exe", "360chromex.exe", "QQBrowser.exe", "2345Explorer.exe", "SogouExplorer.exe", "liebao.exe", "opera.exe", "brave.exe", "vivaldi.exe",
    };

    /// <summary>鼠标位置下的窗口；是本程序自己的窗口或读取不到时返回 null。</summary>
    internal static WindowTarget? AtCursor()
    {
        if (!NativeMethods.GetCursorPos(out var point)) return null;
        var window = NativeMethods.GetAncestor(NativeMethods.WindowFromPoint(point), 2 /* GA_ROOT */);
        return window == IntPtr.Zero ? null : Describe(window);
    }

    internal static WindowTarget? Describe(IntPtr window)
    {
        NativeMethods.GetWindowThreadProcessId(window, out var pid);
        if (pid == 0 || pid == Compat.ProcessId || NativeMethods.GetProcessPath(pid) is not { } path) return null;
        if (Compat.FileName(path).Equals("ApplicationFrameHost.exe", StringComparison.OrdinalIgnoreCase))
        {
            // 商店应用的外框由系统进程绘制，里面的子窗口才属于应用。
            var inner = 0;
            NativeMethods.EnumChildWindows(window, (child, _) =>
            {
                NativeMethods.GetWindowThreadProcessId(child, out var id);
                if (id != 0 && id != pid) inner = id;
                return inner == 0;
            }, IntPtr.Zero);
            if (inner != 0 && NativeMethods.GetProcessPath(inner) is { } real) (pid, path) = (inner, real);
        }
        return new WindowTarget(window, pid, path, NativeMethods.GetWindowTitle(window), NativeMethods.GetProcessCommandLine(pid));
    }

    public static PopupSource Analyze(WindowTarget window, IReadOnlyCollection<InstalledApp> apps, IReadOnlyCollection<AutoStartEntry> autoStarts, SystemLayout layout, SafetyGuard guard)
    {
        var program = window.ProcessPath;
        var host = "";
        if (PathUtil.IsInside(program, layout.Windows) && Hosts.Contains(Compat.FileName(program)) && CommandLine.Parse(window.CommandLine) is { } cmd && Script(cmd) is { } script)
            (host, program) = (Compat.FileName(program), script);

        var owner = PathUtil.IsInside(program, layout.Windows) ? PopupOwner.Windows : Browsers.Contains(Compat.FileName(program)) ? PopupOwner.Browser : PopupOwner.Program;
        var app = owner == PopupOwner.Windows ? null : new AppLocator(apps, layout, guard).Find(program)
            ?? apps.FirstOrDefault(a => a.Kind == AppKind.Store && a.InstallLocation is { } dir && PathUtil.IsInside(program, dir));
        return new PopupSource
        {
            Window = window, Owner = owner, Program = program, Host = host, App = app, Identity = FileIdentity.Read(program),
            StartedBy = owner == PopupOwner.Windows ? [] : autoStarts.Where(e => PathUtil.Same(e.Executable, program)).ToList(),
        };
    }

    /// <summary>从脚本宿主的参数里取出它实际运行的文件。</summary>
    internal static string? Script(CommandLine cmd)
    {
        if (cmd.FileIs("rundll32.exe")) return Existing(PersistenceScanner.ResolveHost(cmd));
        var args = cmd.Arguments;
        for (var i = 0; i < args.Length;)
        {
            while (i < args.Length && args[i] == ' ') i++;
            if (i >= args.Length) break;
            var quoted = args[i] == '"';
            var end = args.IndexOf(quoted ? '"' : ' ', quoted ? i + 1 : i);
            if (end < 0) end = args.Length;
            if (Existing(args[(quoted ? i + 1 : i)..end]) is { } file) return file;
            i = end + 1;
        }
        return null;

        static string? Existing(string text) => Compat.IsPathFullyQualified(text) && PathUtil.Normalize(text) is { } p && File.Exists(p) ? p : null;
    }
}
