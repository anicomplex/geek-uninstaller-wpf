using System.Globalization;
using System.Text;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>要写回的一个注册表键，以及它丢失的值。</summary>
public sealed record SavedKey(RegistryKeyRef Key, IReadOnlyList<RawValue> Values);

/// <summary>卸载程序改动过的值，例如从 PATH 里去掉了自己的目录。</summary>
public sealed record ChangedValue(RegistryKeyRef Key, RawValue Before, RawValue After);

/// <summary>
/// 注册表在某一时刻的内容。卸载前读一遍，卸载后对照，就知道卸载程序删掉了哪些键和值，不必猜测它登记过什么。
/// </summary>
public sealed class RegistryTree
{
    private sealed class Node(string name, long time, List<RawValue> values, Node[] children)
    {
        public string Name { get; } = name;
        public long Time { get; } = time;
        public List<RawValue> Values { get; } = values;
        public Node[] Children { get; } = children;
        public Node? Child(string name) => Children.FirstOrDefault(c => c.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    private static readonly RegistryKeyRef MachineEnvironment = new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Control\Session Manager\Environment");
    private static readonly RegistryKeyRef UserEnvironment = new(RegistryHive.CurrentUser, "Environment");

    /// <summary>软件会登记自己的几处位置。</summary>
    public static IReadOnlyList<RegistryKeyRef> DefaultRoots { get; } =
    [
        new(RegistryHive.LocalMachine, "SOFTWARE"), new(RegistryHive.CurrentUser, "SOFTWARE"),
        new(RegistryHive.LocalMachine, @"SYSTEM\CurrentControlSet\Services"), MachineEnvironment, UserEnvironment,
    ];

    /// <summary>系统自己时刻在改的部分，与卸载无关；最后两项是别处内容的映射，读了会重复。</summary>
    private static readonly HashSet<string> Skipped = new(new[]
    {
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Component Based Servicing", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\SideBySide",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\WINEVT", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Appx",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\AppModel", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\WindowsUpdate",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\DeliveryOptimization", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Diagnostics",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\PushNotifications",
        @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\InProgress", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\Rollback",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Schedule", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Perflib",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\NetworkList", @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Superfetch",
        @"HKLM\SOFTWARE\Microsoft\WindowsRuntime", @"HKLM\SOFTWARE\Microsoft\Windows Defender", @"HKLM\SOFTWARE\Microsoft\Windows Search",
        @"HKLM\SOFTWARE\Microsoft\WindowsSelfHost", @"HKLM\SOFTWARE\Microsoft\SystemCertificates", @"HKLM\SOFTWARE\Classes\Local Settings",
        @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\CloudStore",
        @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\ContentDeliveryManager", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Search",
        @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Notifications", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\Group Policy",
        @"HKCU\SOFTWARE\Microsoft\Windows\Shell", @"HKCU\SOFTWARE\Microsoft\SystemCertificates", @"HKCU\SOFTWARE\Classes\Local Settings",
        // 重启管理器的临时会话，安装或卸载过程中出现，用完就消失。
        @"HKCU\SOFTWARE\Microsoft\RestartManager", @"HKLM\SOFTWARE\Microsoft\RestartManager",
        // 应用包的登记由系统在注册应用包时写入，见 ExternalPackages。
        @"HKLM\SOFTWARE\Classes\PackagedCom", @"HKCU\SOFTWARE\Classes\PackagedCom", @"HKCU\SOFTWARE\Classes\ActivatableClasses",
        @"HKLM\SOFTWARE\Microsoft\SecurityManager", @"HKLM\SOFTWARE\WOW6432Node\Microsoft\SecurityManager",
        @"HKLM\SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\RestrictedServices",
        @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\PushNotifications", @"HKCU\SOFTWARE\Microsoft\Windows\CurrentVersion\AppHost",
        @"HKLM\SOFTWARE\Microsoft\Windows NT\CurrentVersion\Notifications", @"HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\UFH",
        @"HKLM\SOFTWARE\WOW6432Node\Classes", @"HKLM\SOFTWARE\WOW6432Node\WOW6432Node",
    }, StringComparer.OrdinalIgnoreCase);

    private readonly List<(RegistryKeyRef Root, Node Node)> _roots = [];

    public static RegistryTree Read(IEnumerable<RegistryKeyRef> roots, CancellationToken ct = default)
    {
        var tree = new RegistryTree();
        foreach (var root in roots)
        {
            var key = RegistryNative.Open(RegistryNative.Root(root.Hive), root.Path);
            if (key == IntPtr.Zero) continue;
            try { tree._roots.Add((root, ReadNode(key, root.Path, root.ToString(), 0, ct))); }
            finally { RegistryNative.RegCloseKey(key); }
            ct.ThrowIfCancellationRequested();
        }
        return tree;
    }

    private static Node ReadNode(IntPtr key, string name, string path, int depth, CancellationToken ct)
    {
        var time = RegistryNative.LastWrite(key);
        var values = RegistryNative.Values(key);
        var names = RegistryNative.SubKeys(key);
        var children = new Node?[names.Count];
        ForEach(names.Count, depth, i =>
        {
            var childPath = path + "\\" + names[i];
            if (ct.IsCancellationRequested || depth > 200 || Skipped.Contains(childPath)) return;
            var child = RegistryNative.Open(key, names[i]);
            if (child == IntPtr.Zero) return;
            try { children[i] = ReadNode(child, names[i], childPath, depth + 1, ct); }
            finally { RegistryNative.RegCloseKey(child); }
        });
        return new Node(name, time, values, children.OfType<Node>().ToArray());
    }

    /// <summary>上面几层并行，下面的顺序处理。留一部分处理器给别的程序。</summary>
    private static void ForEach(int count, int depth, Action<int> action)
    {
        if (depth < 3 && count > 1) Parallel.For(0, count, new ParallelOptions { MaxDegreeOfParallelism = Math.Max(1, Math.Min(6, Environment.ProcessorCount * 3 / 4)) }, action);
        else for (var i = 0; i < count; i++) action(i);
    }

    /// <summary>当时某个键下的子键名。</summary>
    internal IEnumerable<string> SubKeys(RegistryKeyRef key) => Find(key)?.Children.Select(c => c.Name) ?? [];
    /// <summary>某个键下每个子键的值。</summary>
    internal IEnumerable<IReadOnlyList<RawValue>> Children(RegistryKeyRef key) => Find(key)?.Children.Select(c => (IReadOnlyList<RawValue>)c.Values) ?? [];
    internal IReadOnlyList<RawValue> Values(RegistryKeyRef key) => Find(key)?.Values ?? (IReadOnlyList<RawValue>)[];

    private Node? Find(RegistryKeyRef key)
    {
        foreach (var (root, node) in _roots)
        {
            if (root.Hive != key.Hive || !PathUtil.SameOrInside(key.Path, root.Path)) continue;
            var current = node;
            foreach (var part in key.Path[root.Path.Length..].Split(['\\'], StringSplitOptions.RemoveEmptyEntries))
                if ((current = current!.Child(part)) is null) return null;
            return current;
        }
        return null;
    }

    /// <summary>
    /// 与现在的注册表对照，返回已经消失的键和值。<paramref name="owned"/> 是确定属于该程序的项目，
    /// 即使还在也一并保存，因为接下来清理残留时会删掉它们。
    /// </summary>
    public (List<SavedKey> Removed, List<ChangedValue> Changed) Compare(IEnumerable<LeftoverItem> owned)
    {
        var keys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var values = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var parents = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var item in owned)
        {
            if (item.Kind == LeftoverKind.Service) keys.Add($@"HKLM\SYSTEM\CurrentControlSet\Services\{item.Path}");
            else if (item.Key is { } key && item.Kind == LeftoverKind.RegistryKey) keys.Add(key.ToString());
            else if (item.Key is { } parent && item.Kind == LeftoverKind.RegistryValue)
            {
                values.Add($"{parent}|{item.ValueName}");
                parents.Add(parent.ToString());
            }
        }

        var removed = new List<SavedKey>();
        var changed = new List<ChangedValue>();
        foreach (var (root, node) in _roots) Visit(node, RegistryNative.Root(root.Hive), root.Path, root, 0, false);
        return (removed.OrderBy(k => k.Key.ToString(), StringComparer.OrdinalIgnoreCase).ToList(), changed);

        // parent 为零表示上级已经不在了，或整棵都要保存。
        void Visit(Node node, IntPtr parent, string name, RegistryKeyRef at, int depth, bool whole)
        {
            var path = at.ToString();
            whole |= keys.Contains(path);
            var live = whole || parent == IntPtr.Zero ? IntPtr.Zero : RegistryNative.Open(parent, name);
            try
            {
                if (live == IntPtr.Zero) Add(at, node.Values);
                // 修改时间没变，值就没有变过，不用再读。
                else if (node.Values.Count > 0 && (node.Time == 0 || node.Time != RegistryNative.LastWrite(live) || parents.Contains(path)))
                {
                    var now = RegistryNative.Values(live).GroupBy(v => v.Name, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First(), StringComparer.OrdinalIgnoreCase);
                    var lost = node.Values.Where(v => !now.ContainsKey(v.Name) || values.Contains($"{path}|{v.Name}")).ToList();
                    if (lost.Count > 0) Add(at, lost);
                    if (TracksChanges(path))
                        foreach (var v in node.Values)
                            if (now.TryGetValue(v.Name, out var after) && !v.SameData(after)) lock (changed) changed.Add(new ChangedValue(at, v, after));
                }
                ForEach(node.Children.Length, depth, i => Visit(node.Children[i], live, node.Children[i].Name, new RegistryKeyRef(at.Hive, at.Path + "\\" + node.Children[i].Name), depth + 1, whole || live == IntPtr.Zero));
            }
            finally { if (live != IntPtr.Zero) RegistryNative.RegCloseKey(live); }
        }

        void Add(RegistryKeyRef key, IReadOnlyList<RawValue> list) { lock (removed) removed.Add(new SavedKey(key, list)); }
    }

    /// <summary>值被改掉而不是删掉、又值得还原的地方：环境变量和文件关联。</summary>
    private static bool TracksChanges(string path) =>
        path.Equals(MachineEnvironment.ToString(), StringComparison.OrdinalIgnoreCase) || path.Equals(UserEnvironment.ToString(), StringComparison.OrdinalIgnoreCase)
        || path.StartsWith(@"HKLM\SOFTWARE\Classes\", StringComparison.OrdinalIgnoreCase) || path.StartsWith(@"HKCU\SOFTWARE\Classes\", StringComparison.OrdinalIgnoreCase);

    /// <summary>写回丢失的键和值。已经存在的值不覆盖。</summary>
    /// <returns>没有写成功的键及原因。</returns>
    public static List<string> Apply(IEnumerable<SavedKey> keys)
    {
        var failed = new List<string>();
        foreach (var saved in keys)
        {
            var handle = IntPtr.Zero;
            try
            {
                handle = RegistryNative.Create(RegistryNative.Root(saved.Key.Hive), saved.Key.Path);
                foreach (var value in saved.Values)
                    if (!RegistryNative.HasValue(handle, value.Name)) RegistryNative.SetValue(handle, value);
            }
            // 上级是重启后就消失的临时键，它自己当时也是临时的，不需要还原。
            catch (IOException e) when (e.HResult == RegistryNative.ChildMustBeVolatile) { Log.Info($"跳过临时注册表项：{saved.Key}"); }
            catch (IOException e) { failed.Add($"{saved.Key}：{e.Message}"); }
            finally { if (handle != IntPtr.Zero) RegistryNative.RegCloseKey(handle); }
        }
        return failed;
    }

    /// <summary>改回被改动的值。PATH 只补回缺少的目录；其他值只在卸载后没有再变过时才改。</summary>
    public static List<string> Apply(IEnumerable<ChangedValue> values)
    {
        var failed = new List<string>();
        foreach (var change in values)
        {
            var handle = RegistryNative.Open(RegistryNative.Root(change.Key.Hive), change.Key.Path);
            if (handle == IntPtr.Zero) continue;
            RawValue? now = RegistryNative.Values(handle).Where(v => v.Name.Equals(change.Before.Name, StringComparison.OrdinalIgnoreCase)).Select(v => (RawValue?)v).FirstOrDefault();
            RegistryNative.RegCloseKey(handle);
            if (now is not { } current) continue;

            RawValue? target = null;
            if (current.SameData(change.After)) target = change.Before;
            else if (change.Before.Name.Equals("Path", StringComparison.OrdinalIgnoreCase) && change.Before.Text is { } before && change.After.Text is { } after && current.Text is { } text)
            {
                static string[] Split(string s) => s.Split([';'], StringSplitOptions.RemoveEmptyEntries);
                var missing = Split(before).Except(Split(after), StringComparer.OrdinalIgnoreCase).Except(Split(text), StringComparer.OrdinalIgnoreCase).ToList();
                if (missing.Count > 0) target = new RawValue(current.Name, current.Type, Encoding.Unicode.GetBytes(text.TrimEnd(';') + ";" + string.Join(";", missing) + "\0"));
            }
            if (target is not { } value) continue;
            try
            {
                handle = RegistryNative.Create(RegistryNative.Root(change.Key.Hive), change.Key.Path);
                try { RegistryNative.SetValue(handle, value); }
                finally { RegistryNative.RegCloseKey(handle); }
            }
            catch (IOException e) { failed.Add($"{change.Key} → {change.Before.Name}：{e.Message}"); }
        }
        return failed;
    }

    // ---- 标准 .reg 文本 ----

    public static void Save(string file, IEnumerable<SavedKey> keys)
    {
        using var writer = new StreamWriter(file, false, Encoding.Unicode);
        writer.Write("Windows Registry Editor Version 5.00\r\n");
        foreach (var key in keys)
        {
            // 名称里带换行的写不进文本格式，正常软件不会这样用。
            if (HasBreak(key.Key.Path)) continue;
            writer.Write($"\r\n[{key.Key.FullPath}]\r\n");
            foreach (var value in key.Values)
                if (!HasBreak(value.Name)) writer.Write((value.Name.Length == 0 ? "@" : Quote(value.Name)) + "=" + Format(value) + "\r\n");
        }
    }

    private static bool HasBreak(string s) => s.IndexOfAny(['\r', '\n', '\0']) >= 0;
    private static string Quote(string s) => "\"" + s.Replace(@"\", @"\\").Replace("\"", "\\\"") + "\"";

    internal static string Format(RawValue value)
    {
        // 能原样写成文字的才写成文字，否则用十六进制保住每个字节。
        if (value.Type == 1 && value.Text is { } text && !HasBreak(text) && Encoding.Unicode.GetBytes(text + "\0").SequenceEqual(value.Data)) return Quote(text);
        if (value.Type == 4 && value.Data.Length == 4) return "dword:" + BitConverter.ToUInt32(value.Data, 0).ToString("x8", CultureInfo.InvariantCulture);
        return (value.Type == 3 ? "hex:" : $"hex({value.Type:x}):") + BitConverter.ToString(value.Data).Replace('-', ',').ToLowerInvariant();
    }

    public static List<SavedKey> Load(string file)
    {
        var keys = new List<SavedKey>();
        List<RawValue>? values = null;
        foreach (var line in File.ReadLines(file, Encoding.Unicode))
        {
            if (line.Length == 0 || values is null && line.StartsWith("Windows Registry Editor", StringComparison.Ordinal)) continue;
            if (line[0] == '[' && line.EndsWith(']'))
            {
                values = [];
                keys.Add(new SavedKey(ParseKey(line[1..^1]), values));
                continue;
            }
            if (values is null) throw new FormatException("注册表备份的格式不对");
            var at = 0;
            var name = line[0] == '@' ? "" : Unquote(line, ref at);
            if (line[0] == '@') at = 1;
            if (at >= line.Length || line[at] != '=') throw new FormatException("注册表备份的格式不对");
            values.Add(Parse(name, line[(at + 1)..]));
        }
        return keys;
    }

    private static RegistryKeyRef ParseKey(string path)
    {
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            var prefix = new RegistryKeyRef(hive, "").FullPath;
            if (path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) && path.Length > prefix.Length) return new RegistryKeyRef(hive, path[prefix.Length..]);
        }
        throw new FormatException($"注册表备份里有不认识的位置：{path}");
    }

    private static string Unquote(string line, ref int at)
    {
        if (at >= line.Length || line[at] != '"') throw new FormatException("注册表备份的格式不对");
        var sb = new StringBuilder();
        for (at++; at < line.Length; at++)
        {
            if (line[at] == '"') { at++; return sb.ToString(); }
            if (line[at] == '\\' && at + 1 < line.Length) at++;
            sb.Append(line[at]);
        }
        throw new FormatException("注册表备份的格式不对");
    }

    internal static RawValue Parse(string name, string text)
    {
        if (text.StartsWith('"'))
        {
            var at = 0;
            return new RawValue(name, 1, Encoding.Unicode.GetBytes(Unquote(text, ref at) + "\0"));
        }
        if (text.StartsWith("dword:", StringComparison.Ordinal)) return new RawValue(name, 4, BitConverter.GetBytes(uint.Parse(text[6..], NumberStyles.HexNumber, CultureInfo.InvariantCulture)));
        var colon = text.IndexOf(':');
        if (!text.StartsWith("hex", StringComparison.Ordinal) || colon < 0) throw new FormatException("注册表备份的格式不对");
        var type = colon == 3 ? 3 : int.Parse(text[4..(colon - 1)], NumberStyles.HexNumber, CultureInfo.InvariantCulture);
        var data = text[(colon + 1)..].Split([','], StringSplitOptions.RemoveEmptyEntries).Select(b => byte.Parse(b, NumberStyles.HexNumber, CultureInfo.InvariantCulture)).ToArray();
        return new RawValue(name, type, data);
    }
}
