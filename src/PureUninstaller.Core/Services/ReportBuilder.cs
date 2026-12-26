using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public sealed record ReportOptions
{
    /// <summary>用户对问题的描述。</summary>
    public string Description { get; init; } = "";
    public bool IncludeApps { get; init; } = true;
    public string AppVersion { get; init; } = "";
    public AppSettings Settings { get; init; } = new();
    /// <summary>界面层提供的信息，例如屏幕和缩放。</summary>
    public IReadOnlyList<(string Name, string Value)> Display { get; init; } = [];
}

/// <summary>把环境、软件和错误信息汇总成一份 Markdown，方便交给别人分析。只写文本，不联网。</summary>
public sealed class ReportBuilder(SystemLayout layout, SafetyGuard guard, Redactor redactor)
{
    private static readonly TimeSpan CheckTimeout = TimeSpan.FromSeconds(20);
    private const int MaxProblems = 40;
    private const int MaxLogLines = 150;

    private readonly StringBuilder _sb = new();

    public string LogFolder { get; init; } = AppPaths.LogFolder;
    public Func<List<InstalledApp>> GetDesktopApps { get; init; } = RegistryAppProvider.GetApps;
    public Func<List<InstalledApp>> GetStoreApps { get; init; } = StoreAppProvider.GetApps;
    public InstallRecordStore Records { get; init; } = InstallRecordStore.Default;

    public string Build(ReportOptions options, IProgress<string>? progress = null, CancellationToken ct = default)
    {
        _sb.Clear();
        Line("# 净卸诊断报告").Line();
        Line($"- 生成时间：{DateTime.Now.ToString("yyyy-MM-dd HH:mm:ss zzz", CultureInfo.InvariantCulture)}");
        Line($"- 净卸版本：{options.AppVersion}");
        Line("- 用户名、电脑名、账户 SID、邮箱、QQ 号和微信号已自动替换；其余内容来自本机，发送前请自行过目。").Line();

        Line("## 问题描述").Line();
        Line(options.Description.IsBlank() ? "（未填写）" : Clean(options.Description.Trim())).Line();

        progress?.Report("正在收集环境信息…");
        Section("环境", () => Table(["项目", "值"], Environments().Concat(options.Display).Select(p => new[] { p.Item1, p.Item2 })));
        Section("净卸的设置", () => Table(["项目", "值"], Settings(options.Settings).Select(p => new[] { p.Item1, p.Item2 })));
        ct.ThrowIfCancellationRequested();

        progress?.Report("正在逐项自检…");
        List<InstalledApp> desktop = [], store = [];
        Section("自检", () => SelfCheck(ref desktop, ref store, ct));
        ct.ThrowIfCancellationRequested();

        progress?.Report("正在整理错误信息…");
        Section("错误和警告（最近 7 天）", Problems);
        Section("系统记录的崩溃（最近 30 天）", Crashes);
        ct.ThrowIfCancellationRequested();

        progress?.Report("正在分析已安装的软件…");
        Section("软件", () => Apps(desktop, store, options.IncludeApps, ct));
        Section("安装监控记录", MonitorRecords);
        Section($"最近日志（末尾 {MaxLogLines} 行）", RecentLog);
        return _sb.ToString();
    }

    // ---- 环境 ----

    private IEnumerable<(string, string)> Environments()
    {
        const string cv = @"SOFTWARE\Microsoft\Windows NT\CurrentVersion";
        var build = Reg(cv, "CurrentBuild") ?? "";
        var product = Reg(cv, "ProductName") ?? "未知";
        // Windows 11 的 ProductName 仍写着 Windows 10，要按内部版本号判断。
        if (int.TryParse(build, out var number) && number >= 22000) product = product.Replace("Windows 10", "Windows 11");
        yield return ("系统", $"{product} {Reg(cv, "DisplayVersion")}（{build}.{Reg(cv, "UBR")}）");
        yield return ("架构", $"系统 {(Environment.Is64BitOperatingSystem ? "64 位" : "32 位")}（{Environment.GetEnvironmentVariable("PROCESSOR_ARCHITECTURE")}），进程 {(Environment.Is64BitProcess ? "64 位" : "32 位")}");
        yield return (".NET Framework", $"{Reg(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Version")}（Release {Reg(@"SOFTWARE\Microsoft\NET Framework Setup\NDP\v4\Full", "Release")}），运行时 {Environment.Version}");
        yield return ("处理器", $"{Reg(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0", "ProcessorNameString")?.Trim()}，{Environment.ProcessorCount} 线程");
        yield return ("内存", NativeMethods.GetMemory() is { } m ? $"共 {PathUtil.FormatSize(m.Total)}，可用 {PathUtil.FormatSize(m.Free)}" : "未知");
        foreach (var drive in InstallSnapshot.FixedDrives())
        {
            var text = Try(() => new DriveInfo(drive)) is { } d ? Try(() => $"{d.DriveFormat}，共 {PathUtil.FormatSize(d.TotalSize)}，可用 {PathUtil.FormatSize(d.AvailableFreeSpace)}") : null;
            yield return ($"磁盘 {drive.TrimEnd('\\')}", text ?? "读取失败");
        }
        yield return ("语言与时区", $"{CultureInfo.CurrentUICulture.Name}，{TimeZoneInfo.Local.Id}");
        yield return ("管理员权限", YesNo(new WindowsPrincipal(WindowsIdentity.GetCurrent()).IsInRole(WindowsBuiltInRole.Administrator)));
        var lastSid = Reg(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Authentication\LogonUI", "LastLoggedOnUserSID");
        yield return ("以登录账户运行", lastSid is null ? "未知" : lastSid == WindowsIdentity.GetCurrent().User?.Value ? "是" : "否（提权用了另一个账户，读到的是那个账户的软件和设置）");
        yield return ("UAC", Reg(@"SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System", "EnableLUA") switch { "0" => "关闭", "1" => "开启", _ => "未知" });
        yield return ("智能应用控制", Reg(@"SYSTEM\CurrentControlSet\Control\CI\Policy", "VerifiedAndReputablePolicyState") switch { "0" => "关闭", "1" => "开启", "2" => "评估中", _ => "未知" });
        yield return ("系统保护（还原点）", Reg(cv + @"\SystemRestore", "RPSessionInterval") switch { "0" => "关闭", "1" => "开启", _ => "未知" });
        yield return ("等待重启", PendingReboot());
        yield return ("系统已运行", $"{TimeSpan.FromMilliseconds(NativeMethods.GetTickCount64()).TotalHours:0.0} 小时");
    }

    private static string PendingReboot()
    {
        using var servicing = new RegistryKeyRef(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing\RebootPending").Open();
        using var session = new RegistryKeyRef(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager").Open();
        var files = (session?.GetValue("PendingFileRenameOperations") as string[])?.Count(s => s.StartsWith(@"\??\", StringComparison.Ordinal)) ?? 0;
        return (servicing is not null ? "是（系统更新）" : "否") + (files > 0 ? $"，另有 {files} 个文件登记在重启时处理" : "");
    }

    private IEnumerable<(string, string)> Settings(AppSettings s)
    {
        yield return ("程序位置", Compat.ProcessPath);
        yield return ("主题", $"{s.Theme}，亮色 {s.LightTheme}，暗色 {s.DarkTheme}，云母 {YesNo(s.UseMica)}");
        yield return ("移入回收站", YesNo(s.UseRecycleBin));
        yield return ("创建还原点", YesNo(s.CreateRestorePoint));
        yield return ("完整备份", $"{YesNo(s.FullBackup)}，{(s.BackupDays == 0 ? "一直保留" : $"保留 {s.BackupDays} 天")}");
        yield return ("批量静默 / 自动清理", $"{YesNo(s.SilentBatch)} / {YesNo(s.AutoCleanBatch)}");
        yield return ("信任的检测结果", $"{s.TrustedFindings.Count} 项");
    }

    // ---- 自检 ----

    private void SelfCheck(ref List<InstalledApp> desktop, ref List<InstalledApp> store, CancellationToken ct)
    {
        var rows = new List<string[]>();
        var errors = new List<(string Name, Exception Error)>();
        List<InstalledApp> d = [], s = [];

        void Check(string name, Func<string> action)
        {
            ct.ThrowIfCancellationRequested();
            var watch = Stopwatch.StartNew();
            string state, detail;
            try
            {
                var task = Task.Run(action, CancellationToken.None);
                if (task.Wait(CheckTimeout)) (state, detail) = ("正常", task.Result);
                else (state, detail) = ("超时", $"{CheckTimeout.TotalSeconds:0} 秒内没有完成");
            }
            catch (AggregateException e)
            {
                var error = e.InnerException ?? e;
                (state, detail) = ("失败", error.Message);
                errors.Add((name, error));
            }
            rows.Add([name, state, detail, $"{watch.ElapsedMilliseconds} ms"]);
        }

        Check("读取桌面程序", () => { d = GetDesktopApps(); return $"{d.Count} 个"; });
        Check("读取商店应用", () => { s = GetStoreApps(); return $"{s.Count} 个"; });
        Check("读取运行中的进程", () => $"{ProcessService.GetProcesses().Count} 个");
        Check("读取服务、任务和启动项", () =>
        {
            var entries = PersistenceScanner.Scan(layout);
            int N(LeftoverKind k) => entries.Count(e => e.Kind == k);
            return $"服务 {N(LeftoverKind.Service)}，计划任务 {N(LeftoverKind.ScheduledTask)}，启动项 {N(LeftoverKind.RegistryValue)}";
        });
        Check("读取防火墙规则", () => $"{LeftoverScanner.FirewallRules().Count()} 条绑定到程序");
        Check("读写快捷方式", () => ShellLink.RunSta(() =>
        {
            var file = Path.Combine(Path.GetTempPath(), $"pu-{Guid.NewGuid():N}.lnk");
            try
            {
                var target = Path.Combine(Environment.SystemDirectory, "notepad.exe");
                ShellLink.Create(file, target);
                var read = ShellLink.Read(file)?.Target;
                return PathUtil.Same(read ?? "", target) ? "读写一致" : throw new InvalidOperationException($"写入 {target}，读到 {read ?? "空"}");
            }
            finally { File.Delete(file); }
        }));
        Check("读取快捷方式", () => $"{LeftoverScanner.EnumerateShortcuts(layout).Count()} 个");
        Check("读取使用记录", () =>
        {
            var reader = new UsageReader(layout, SafetyGuard.Current);
            var usage = reader.Read(d.Concat(s).ToList()).Values;
            return $"打开记录 {reader.Launches().Count} 条，运行记录 {reader.Runs().Count} 条，对上 {usage.Count(u => u.Last is not null || u.Count > 0)} 个软件";
        });
        Check("读取回收站", () => $"{RecycleBin.Current.Items().Count} 项");
        Check("读取恢复记录", () => $"{RecoveryCenter.Default.Load().Count} 条清理记录，{AppBackupStore.Default.Load().Count} 份完整备份");
        Check("加载流氓软件规则", () =>
        {
            var (rules, error) = RogueRuleSet.LoadAll(AppPaths.UserRulesFile);
            return error is null ? $"版本 {rules.Version}，{rules.Rules.Count} 条" : throw new InvalidOperationException(error);
        });
        Check("写入数据目录", () =>
        {
            var file = Path.Combine(AppPaths.DataFolder, "write-test.tmp");
            Directory.CreateDirectory(AppPaths.DataFolder);
            File.WriteAllText(file, "ok");
            File.Delete(file);
            return "可写";
        });
        (desktop, store) = (d, s);

        Table(["项目", "结果", "说明", "用时"], rows);
        foreach (var (name, error) in errors)
        {
            Line($"**{name}** 失败详情：").Line();
            Code(error.ToString());
        }
    }

    // ---- 错误 ----

    internal sealed record LogEntry(string Day, string Time, string Level, string Text);

    private static readonly Regex EntryStart = new(@"^(\d\d:\d\d:\d\d) \[(\w+)\] (.*)$", RegexOptions.Compiled);

    internal static List<LogEntry> ParseLog(string day, IEnumerable<string> lines)
    {
        var entries = new List<LogEntry>();
        foreach (var line in lines)
        {
            var m = EntryStart.Match(line);
            if (m.Success) entries.Add(new LogEntry(day, m.Groups[1].Value, m.Groups[2].Value, m.Groups[3].Value));
            else if (entries.Count > 0) entries[^1] = entries[^1] with { Text = entries[^1].Text + "\n" + line };
        }
        return entries;
    }

    private List<string> LogFiles() => FileTree.Children(LogFolder).OfType<FileInfo>()
        .Where(f => f.Extension.Equals(".log", StringComparison.OrdinalIgnoreCase) && f.LastWriteTime > DateTime.Now.AddDays(-7))
        .OrderBy(f => f.Name, StringComparer.Ordinal).Select(f => f.FullName).ToList();

    private void Problems()
    {
        var entries = LogFiles().SelectMany(f => ParseLog(Compat.FileStem(f), File.ReadLines(f))).ToList();
        // 卸载过程中的失败是以普通信息写入的，这里一并挑出来。
        var problems = entries.Where(e => e.Level is "ERROR" or "WARN" || Regex.IsMatch(e.Text, "删除失败|已拒绝|未完全清除|无法|失败|错误码|超时"))
            .GroupBy(e => e.Text).Select(g => (Last: g.Last(), Count: g.Count())).ToList();
        if (problems.Count == 0)
        {
            Line("没有记录到错误或警告。").Line();
            return;
        }
        if (problems.Count > MaxProblems) Line($"共 {problems.Count} 种，只列出最近 {MaxProblems} 种。").Line();
        foreach (var (last, count) in problems.Skip(Math.Max(0, problems.Count - MaxProblems)).Reverse())
        {
            var lines = last.Text.Split('\n');
            Line($"- `{last.Day} {last.Time}` **{last.Level}**{(count > 1 ? $" ×{count}" : "")} {Inline(lines[0])}");
            if (lines.Length > 1) Line().Code(string.Join("\n", lines.Skip(1).Take(40)));
        }
        Line();
    }

    private void Crashes()
    {
        var crashes = CrashLog.Read();
        if (crashes.Count == 0) Line("没有净卸的崩溃记录。").Line();
        foreach (var (title, text) in crashes)
        {
            Line($"**{title}**").Line();
            Code(text);
        }
    }

    private void RecentLog()
    {
        if (LogFiles().LastOrDefault() is not { } file) { Line("没有日志。").Line(); return; }
        var lines = File.ReadAllLines(file);
        Code(string.Join("\n", lines.Skip(Math.Max(0, lines.Length - MaxLogLines))));
    }

    // ---- 软件 ----

    private void Apps(List<InstalledApp> desktop, List<InstalledApp> store, bool include, CancellationToken ct)
    {
        Line($"桌面程序 {desktop.Count} 个，商店应用 {store.Count} 个。").Line();
        if (!include)
        {
            Line("生成报告时选择了不包含软件清单。").Line();
            return;
        }

        var scanner = new LeftoverScanner(layout, guard);
        var rows = new List<string[]>();
        foreach (var app in desktop)
        {
            ct.ThrowIfCancellationRequested();
            var dir = scanner.GetInstallDirectory(app);
            var problems = new List<string>();
            if (UninstallCommandBuilder.IsUninstallerMissing(app)) problems.Add("卸载程序缺失");
            if (dir is null) problems.Add("安装目录未知");
            else if (!Directory.Exists(dir)) problems.Add("安装目录不存在");
            else if (!guard.CanDeleteFolder(dir)) problems.Add("安装目录受保护");
            rows.Add([app.Name, app.Version, app.Publisher, app.Is32Bit ? "32" : "64", UninstallCommandBuilder.Detect(app).ToString(),
                YesNo(UninstallCommandBuilder.SupportsSilent(app)), dir ?? "", string.Join("、", problems)]);
        }
        Line("### 桌面程序").Line();
        Table(["名称", "版本", "厂商", "位数", "安装包", "静默", "安装目录", "异常"], rows);

        var broken = desktop.Where(a => UninstallCommandBuilder.IsUninstallerMissing(a)).ToList();
        if (broken.Count > 0)
        {
            Line("### 卸载程序缺失的条目").Line();
            Table(["名称", "登记的卸载命令", "注册表位置"], broken.Select(a => new[] { a.Name, a.UninstallString ?? a.QuietUninstallString ?? "", a.RegistryKey?.ToString() ?? "" }));
        }
        if (store.Count > 0)
        {
            Line("### 商店应用").Line();
            Table(["名称", "版本", "包名"], store.Select(a => new[] { a.Name, a.Version, a.PackageFamilyName ?? "" }));
        }
    }

    private void MonitorRecords()
    {
        var records = Records.Load();
        if (records.Count == 0) { Line("没有记录。").Line(); return; }
        Table(["名称", "时间", "确定 / 待核对", "备注"], records.Select(r => new[]
        {
            r.Name, r.FinishedAt.ToString("yyyy-MM-dd HH:mm", CultureInfo.InvariantCulture),
            $"{r.Items.Count(i => i.Confidence == Confidence.High)} / {r.Items.Count(i => i.Confidence == Confidence.Low)}", $"{r.Notes.Count} 条",
        }));
    }

    // ---- Markdown ----

    /// <summary>某一部分出错时写明原因，不影响其余内容。</summary>
    private void Section(string title, Action body)
    {
        Line($"## {title}").Line();
        try { body(); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            Line("这一部分收集失败：").Line();
            Code(e.ToString());
        }
    }

    private ReportBuilder Line(string text = "")
    {
        _sb.Append(text).Append("\r\n");
        return this;
    }

    private void Table(string[] header, IEnumerable<string[]> rows)
    {
        Line("| " + string.Join(" | ", header) + " |").Line("|" + string.Concat(header.Select(_ => " --- |")));
        foreach (var row in rows) Line("| " + string.Join(" | ", row.Select(Inline)) + " |");
        Line();
    }

    private void Code(string text)
    {
        text = Clean(text).Replace("\r\n", "\n").TrimEnd();
        // 围栏要比内容里最长的一串反引号更长。
        var longest = Regex.Matches(text, "`+").Cast<Match>().Select(m => m.Length).DefaultIfEmpty(0).Max();
        var fence = new string('`', Math.Max(3, longest + 1));
        Line(fence + "text").Line(text.Replace("\n", "\r\n")).Line(fence).Line();
    }

    private string Clean(string? text) => redactor.Clean(text);

    private string Inline(string? text) =>
        Regex.Replace(Regex.Replace(Clean(text), @"[\r\n\t]+", " "), @"([|`*_<>\[\]])", @"\$1");

    private static string YesNo(bool value) => value ? "是" : "否";

    private static string? Reg(string path, string value)
    {
        try
        {
            using var key = new RegistryKeyRef(RegistryHive.LocalMachine, path).Open();
            return key?.GetValue(value)?.ToString();
        }
        catch (Exception e) when (e is System.Security.SecurityException or UnauthorizedAccessException or IOException) { return null; }
    }

    private static T? Try<T>(Func<T> get) where T : class
    {
        try { return get(); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return null; }
    }
}
