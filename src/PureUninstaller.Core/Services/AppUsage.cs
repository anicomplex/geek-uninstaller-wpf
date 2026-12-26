using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>一个程序的使用情况。</summary>
/// <param name="Last">最近一次使用的本地时间。</param>
/// <param name="Count">从桌面、开始菜单、任务栏或资源管理器打开的次数，没有记录时为 0。</param>
/// <param name="OnlyRan">只知道它运行过。它会自动启动，所以不能说明有人用过。</param>
public sealed record AppUsage(DateTime? Last, int Count, bool OnlyRan)
{
    public string Text(DateTime now)
    {
        if (Last is not { } last) return Count > 0 ? $"{Count} 次" : "无记录";
        var days = (now.Date - last.Date).Days;
        var when = days switch { <= 0 => "今天", 1 => "昨天", < 30 => $"{days} 天前", < 365 => $"{days / 30} 个月前", _ => $"{days / 365} 年前" };
        return OnlyRan ? $"{when}运行过" : Count > 0 ? $"{when} · {Count} 次" : when;
    }

    public string Detail => Last is null && Count == 0
        ? "Windows 没有留下打开它的记录。\n可能很久没用过，也可能是运行库、后台组件，或者找不到它装在哪里。"
        : OnlyRan ? $"最近运行：{Last:yyyy-MM-dd HH:mm}\n它会自动启动，没有找到手动打开的记录。"
        : (Last is null ? "" : $"最近使用：{Last:yyyy-MM-dd HH:mm}\n")
          + (Count > 0 ? $"打开过 {Count} 次，由 Windows 统计，不包括从其他软件里启动的。" : "没有找到打开次数。");
}

/// <summary>
/// 从 Windows 自己的记录里读取程序的使用情况，只读注册表，不另外收集。
/// UserAssist 记录从桌面环境打开程序的次数和时间；BAM 记录每个程序最近一次运行的时间，自动启动的也算。
/// </summary>
public sealed class UsageReader(SystemLayout layout, SafetyGuard guard)
{
    private const string Cv = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\UserAssist", Bam = @"SYSTEM\CurrentControlSet\Services\bam";

    public RegistryKeyRef UserAssist { get; init; } = new(RegistryHive.CurrentUser, Cv);
    public IReadOnlyList<RegistryKeyRef> Activity { get; init; } = BamKeys();
    public Func<List<AutoStartEntry>> AutoStarts { get; init; } = () => PersistenceScanner.Scan(layout);
    public Func<string, string?> Device { get; init; } = CreateDeviceMap();

    /// <summary>一条打开记录。名称是程序路径、快捷方式路径或应用标识。</summary>
    internal sealed record Launch(string Name, int Count, DateTime? Last)
    {
        public bool IsShortcut => Name.EndsWith(".lnk", StringComparison.OrdinalIgnoreCase);
    }

    private static List<RegistryKeyRef> BamKeys()
    {
        using var user = WindowsIdentity.GetCurrent();
        return user.User is { } sid ? new[] { @"\State\UserSettings\", @"\UserSettings\" }.Select(p => new RegistryKeyRef(RegistryHive.LocalMachine, Bam + p + sid.Value)).ToList() : [];
    }

    internal List<Launch> Launches()
    {
        var list = new List<Launch>();
        using var root = UserAssist.Open();
        foreach (var group in root?.GetSubKeyNames() ?? [])
        {
            using var key = root!.OpenSubKey(group + @"\Count");
            foreach (var value in key?.GetValueNames() ?? [])
            {
                // Windows 7 起每条 72 字节：4 处是次数，12 处是在前台的毫秒数，60 处是最近一次的时间。
                if (key!.GetValue(value) is not byte[] { Length: >= 68 } data || Resolve(Rot13(value)) is not { } name) continue;
                var (count, last) = (BitConverter.ToInt32(data, 4), Time(data, 60));
                // 新建账户时，Windows 会给几个自带应用预置假的记录，好让它们排在开始菜单前面：每次都是整整 30 秒。
                if (count > 0 && BitConverter.ToUInt32(data, 12) == count * 30_000L) continue;
                if (count is < 0 or > 10_000_000) count = 0;
                if (count > 0 || last is not null) list.Add(new(name, count, last));
            }
        }
        return list;
    }

    /// <summary>最近运行过的程序，名称是程序路径或商店应用的包系列名。</summary>
    internal List<(string Name, DateTime Last)> Runs()
    {
        var list = new List<(string, DateTime)>();
        foreach (var source in Activity)
        {
            using var key = source.Open();
            foreach (var name in key?.GetValueNames() ?? [])
                if (key!.GetValue(name) is byte[] { Length: >= 8 } data && Time(data, 0) is { } last && (name.StartsWith('\\') ? Device(name) : name) is { } path) list.Add((path, last));
        }
        return list;
    }

    private static DateTime? Time(byte[] data, int offset)
    {
        var ticks = BitConverter.ToInt64(data, offset);
        // 早于 2000 年或在未来的都不是有效时间。
        return ticks > new DateTime(2000, 1, 1).ToFileTimeUtc() && ticks < DateTime.UtcNow.AddDays(2).ToFileTimeUtc() ? DateTime.FromFileTimeUtc(ticks).ToLocalTime() : null;
    }

    internal static string Rot13(string text) => new(text.Select(c => c switch
    {
        >= 'a' and <= 'z' => (char)((c - 'a' + 13) % 26 + 'a'), >= 'A' and <= 'Z' => (char)((c - 'A' + 13) % 26 + 'A'), _ => c,
    }).ToArray());

    /// <summary>系统目录以 GUID 开头，例如 {6D809377-…}\App\app.exe。</summary>
    internal static string? Resolve(string name)
    {
        if (name.StartsWith("UEME_", StringComparison.Ordinal)) return null;
        if (name.Length < 39 || name[0] != '{' || name[37] != '}' || name[38] != '\\' || !Guid.TryParse(name[..38], out var id)) return name;
        return KnownFolder(id) is { } folder ? folder + name[38..] : null;
    }

    [DllImport("shell32.dll")]
    private static extern int SHGetKnownFolderPath([MarshalAs(UnmanagedType.LPStruct)] Guid id, uint flags, IntPtr token, out IntPtr path);

    private static string? KnownFolder(Guid id)
    {
        var ok = SHGetKnownFolderPath(id, 0x4000 /* 不检查是否存在 */, IntPtr.Zero, out var pointer) == 0;
        try { return ok ? Marshal.PtrToStringUni(pointer) : null; }
        finally { Marshal.FreeCoTaskMem(pointer); }
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint QueryDosDeviceW(string device, [Out] char[] target, uint max);

    /// <summary>\Device\HarddiskVolume3\a.exe → C:\a.exe</summary>
    private static Func<string, string?> CreateDeviceMap()
    {
        var devices = new Lazy<List<(string Device, string Drive)>>(() =>
        {
            var list = new List<(string, string)>();
            var buffer = new char[1024];
            foreach (var drive in Environment.GetLogicalDrives().Select(d => d[..2]))
                if (QueryDosDeviceW(drive, buffer, (uint)buffer.Length) > 0) list.Add((new string(buffer, 0, Array.IndexOf(buffer, '\0')) + "\\", drive + "\\"));
            return list;
        });
        return path => devices.Value.FirstOrDefault(d => path.StartsWith(d.Device, StringComparison.OrdinalIgnoreCase)) is { Device: { } device, Drive: var drive } ? drive + path[device.Length..] : null;
    }

    private static readonly Regex Setup = new(@"^(unins\w*|.*uninst.*|setup|install(er)?|卸载.*)\.exe$", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>打开卸载程序或安装程序不算使用。</summary>
    private static bool IsProgram(string path) => Compat.Extension(path).Equals(".exe", StringComparison.OrdinalIgnoreCase) && !Setup.IsMatch(Compat.FileName(path));

    /// <summary>读取失败时返回空表，不影响程序列表。</summary>
    public Dictionary<string, AppUsage> Read(IReadOnlyCollection<InstalledApp> apps)
    {
        try { return ReadAll(apps); }
        catch (Exception e)
        {
            Log.Warn($"读取使用记录失败：{e.Message}");
            return [];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Dictionary<string, AppUsage> ReadAll(IReadOnlyCollection<InstalledApp> apps)
    {
        var launches = Launches();
        var runs = Runs();
        var result = new Dictionary<string, AppUsage>(StringComparer.OrdinalIgnoreCase);

        foreach (var app in apps.Where(a => a.Kind == AppKind.Store && a.PackageFamilyName is { Length: > 0 }))
            result[app.Id] = Sum(launches.Where(l => l.Name.StartsWith(app.PackageFamilyName + "!", StringComparison.OrdinalIgnoreCase)).ToList(), [],
                runs.Where(r => r.Name.Equals(app.PackageFamilyName, StringComparison.OrdinalIgnoreCase)).Select(r => r.Last).ToList(), autoStarts: true);
        if (apps.All(a => a.Kind == AppKind.Store)) return result;

        var links = ShellLink.RunSta(() => LeftoverScanner.EnumerateShortcuts(layout).Select(ShellLink.Read).OfType<ShortcutInfo>().ToList());
        var targets = links.GroupBy(l => l.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => PathUtil.Normalize(g.First().Target), StringComparer.OrdinalIgnoreCase);
        // 有些软件用自己起的标识登记，例如 Chrome，要从快捷方式里查出它对应哪个程序。
        var ids = links.Where(l => l.AppId.Length > 0 && PathUtil.Normalize(l.Target) is not null).GroupBy(l => l.AppId, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => PathUtil.Normalize(g.First().Target)!, StringComparer.OrdinalIgnoreCase);

        var scanner = new LeftoverScanner(layout, guard);
        var folders = new List<(InstalledApp App, string Folder)>();
        var names = new Dictionary<string, InstalledApp>(StringComparer.Ordinal);
        foreach (var app in apps.Where(a => a.Kind == AppKind.Desktop))
        {
            if (scanner.GetInstallDirectory(app) is { } dir && IsOwn(dir)) { folders.Add((app, dir)); continue; }
            // 不知道装在哪里的，按同名快捷方式找。
            var name = NameMatcher.Normalize(app.Name);
            if (!NameMatcher.IsUsable(name)) continue;
            names[name] = app;
            foreach (var target in links.Where(l => LinkName(l.Path) == name).Select(l => PathUtil.Normalize(l.Target)).OfType<string>())
                if (IsProgram(target) && Path.GetDirectoryName(target) is { } own && IsOwn(own)) folders.Add((app, own));
        }

        // 目录越深越具体。登记在同一个目录的几个条目都算。
        List<InstalledApp> Owners(string? file)
        {
            if (file is null || !IsProgram(file)) return [];
            var owners = folders.Where(f => PathUtil.IsInside(file, f.Folder)).ToList();
            var depth = owners.Count == 0 ? 0 : owners.Max(o => o.Folder.Length);
            return owners.Where(o => o.Folder.Length == depth).Select(o => o.App).Distinct().ToList();
        }

        var programs = apps.ToDictionary(a => a.Id, _ => new List<Launch>(), StringComparer.OrdinalIgnoreCase);
        var shortcuts = apps.ToDictionary(a => a.Id, _ => new List<Launch>(), StringComparer.OrdinalIgnoreCase);
        var ran = apps.ToDictionary(a => a.Id, _ => new List<DateTime>(), StringComparer.OrdinalIgnoreCase);
        foreach (var launch in launches)
        {
            if (launch.IsShortcut)
            {
                var owners = Owners(targets.TryGetValue(launch.Name, out var target) ? target : null);
                if (owners.Count == 0 && names.TryGetValue(LinkName(launch.Name), out var same)) owners = [same];
                owners.ForEach(a => shortcuts[a.Id].Add(launch));
            }
            else Owners(launch.Name.Contains('\\') ? PathUtil.Normalize(launch.Name) : ids.TryGetValue(launch.Name, out var file) ? file : null).ForEach(a => programs[a.Id].Add(launch));
        }
        foreach (var (name, last) in runs.Where(r => r.Name.Contains('\\'))) Owners(PathUtil.Normalize(name)).ForEach(a => ran[a.Id].Add(last));

        var starting = AutoStarts().Select(e => PathUtil.Normalize(e.Executable)).OfType<string>()
            .Concat(links.Where(l => l.Path.IndexOf(@"\Programs\Startup\", StringComparison.OrdinalIgnoreCase) >= 0).Select(l => PathUtil.Normalize(l.Target)).OfType<string>()).ToList();
        foreach (var app in apps.Where(a => a.Kind == AppKind.Desktop))
        {
            var own = folders.Where(f => ReferenceEquals(f.App, app)).Select(f => f.Folder).ToList();
            result[app.Id] = Sum(programs[app.Id], shortcuts[app.Id], ran[app.Id], ran[app.Id].Count > 0 && starting.Any(s => own.Any(f => PathUtil.IsInside(s, f))));
        }
        return result;
    }

    /// <summary>点快捷方式打开时，快捷方式和程序各记一次，所以取较大的，不相加。</summary>
    private static AppUsage Sum(List<Launch> programs, List<Launch> shortcuts, List<DateTime> runs, bool autoStarts)
    {
        var count = Math.Max(programs.Sum(l => l.Count), shortcuts.Sum(l => l.Count));
        var opened = programs.Concat(shortcuts).Max(l => l.Last);
        DateTime? ran = runs.Count > 0 ? runs.Max() : null;
        if (opened is null && count == 0) return new(ran, 0, ran is not null && autoStarts);
        // 不会自动启动的软件，运行过就是用过，例如从别的启动工具里打开。
        return new(!autoStarts && ran > (opened ?? DateTime.MinValue) ? ran : opened, count, false);
    }

    private static string LinkName(string path) => NameMatcher.Normalize(Path.GetFileNameWithoutExtension(path));

    /// <summary>登记成 Program Files 或系统目录的不能用，否则别的程序都会算到它头上。</summary>
    private bool IsOwn(string folder) => folder.Length > 3 && !PathUtil.SameOrInside(folder, layout.Windows)
        && !layout.ApplicationRoots.Append(layout.UserProfile).Any(r => PathUtil.SameOrInside(r, folder));
}
