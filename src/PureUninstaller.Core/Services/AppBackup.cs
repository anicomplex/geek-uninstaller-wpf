using System.Globalization;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.RegularExpressions;
using Microsoft.Win32;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

/// <summary>没法完整备份，消息可以直接给用户看。</summary>
public sealed class BackupException(string message) : Exception(message);

/// <summary>一份已保存的完整备份。</summary>
public sealed record SavedApp
{
    public required string Folder { get; init; }
    public string Name { get; init; } = "";
    public string AppVersion { get; init; } = "";
    public DateTime Time { get; init; }
    /// <summary>这次卸载连同残留处理全部结束的时间，用来认出属于它的清理记录。</summary>
    public DateTime Settled { get; init; }
    /// <summary>卸载条目。它还在，说明软件还装着。</summary>
    public RegistryKeyRef? Entry { get; init; }
    /// <summary>存有文件的磁盘。文件和软件放在同一个磁盘，还原时移动回去就行。</summary>
    public IReadOnlyList<string> Drives { get; init; } = [];
    public IReadOnlyList<string> Tasks { get; init; } = [];
    public IReadOnlyList<ChangedValue> Changed { get; init; } = [];
    /// <summary>设置过特殊权限的文件夹和文件。</summary>
    public IReadOnlyList<(string Path, string Sddl)> Permissions { get; init; } = [];
    /// <summary>只读、隐藏、系统属性。硬链接会跟着原文件变，所以单独记下。</summary>
    public IReadOnlyList<(string Path, FileAttributes Value)> Attributes { get; init; } = [];
    /// <summary>被卸载程序注销的右键菜单应用包。</summary>
    public IReadOnlyList<ExternalPackage> Packages { get; init; } = [];
    /// <summary>卸载程序删掉、但不在备份里的文件。</summary>
    public IReadOnlyList<string> Missing { get; init; } = [];
    /// <summary>被卸载程序改写后留在原处的文件，和它们当时的 SHA-256。还原时只有内容没再变过才换回来。</summary>
    public IReadOnlyList<(string Path, string Hash)> Rewritten { get; init; } = [];
    public int FileCount { get; init; }
    public long SizeBytes { get; init; }
    public int KeyCount { get; init; }
    public bool HasService { get; init; }
    public bool Restored { get; init; }
    /// <summary>软件只卸载了一半，或上次只还原了一部分：卸载条目虽然还在，仍可以还原。</summary>
    public bool Partial { get; init; }

    public string Id => Compat.FileName(Folder);
}

public sealed record AppRestoreResult(int Files, int Kept, IReadOnlyList<string> Failed, bool NeedsRestart)
{
    public bool Ok => Failed.Count == 0;
    /// <summary>卸载后另外清理掉、现在已经找不回的残留。</summary>
    public IReadOnlyList<string> Lost { get; init; } = [];
}

/// <summary>
/// 软件的完整备份：在运行卸载程序之前保存程序文件、数据、快捷方式、安装缓存和计划任务，
/// 卸载之后对照注册表，把被删掉的登记信息一并存下。
/// 文件在卸载前就复制成独立的一份，卸载程序怎么改写、删除原文件都影响不到备份。
/// </summary>
public sealed class AppBackupStore(SystemLayout layout, SafetyGuard guard, string root, bool protect)
{
    private const string Altered = "（内容被改写）", Manifest = "backup.json", RegistryFile = "registry.reg", VolumeFolder = "PureUninstaller.Backup";
    private const long Reserve = 256L << 20, LinkAbove = 1L << 20;
    private const int DiskFull = unchecked((int)0x80070070), SharingViolation = unchecked((int)0x80070020), LockViolation = unchecked((int)0x80070021);
    private const FileAttributes Special = FileAttributes.ReadOnly | FileAttributes.Hidden | FileAttributes.System;
    private readonly SystemLayout layout = layout;
    private readonly SafetyGuard guard = guard;
    private readonly string root = root;

    /// <summary>备份里可能有要放回系统目录的文件，所以存放在只有管理员能改的位置。</summary>
    public static AppBackupStore Default { get; } = new(SystemLayout.Current, SafetyGuard.Current, Path.Combine(SystemLayout.Current.ProgramData, "PureUninstaller", "Backup"), true);

    public IReadOnlyList<RegistryKeyRef> RegistryRoots { get; init; } = RegistryTree.DefaultRoots;
    internal Func<string, long> FreeSpace { get; init; } = drive => new DriveInfo(drive).AvailableFreeSpace;

    private void RequireSpace(string drive, long bytes)
    {
        var free = FreeSpace(drive);
        if (free < bytes + Reserve)
            throw new BackupException($"{drive} 盘空间不够，备份需要 {PathUtil.FormatSize(bytes)}，另外要留 {PathUtil.FormatSize(Reserve)}，现在只剩 {PathUtil.FormatSize(free)}。请先清理磁盘，或取消勾选“完整备份”后再卸载");
    }

    private string RootOn(string drive) => drive.Equals(root[..1], StringComparison.OrdinalIgnoreCase) ? root : $@"{drive}:\{VolumeFolder}";
    private string FilesOn(string id, string drive) => Path.Combine(RootOn(drive), id, drive.ToUpperInvariant());

    /// <summary>超过 260 个字符的路径要加这个前缀，备份目录会让原来的路径变长。</summary>
    private static string Long(string path) => path.StartsWith(@"\\", StringComparison.Ordinal) ? path : @"\\?\" + path;
    private static string Short(string path) => path.StartsWith(@"\\?\", StringComparison.Ordinal) ? path[4..] : path;

    // ---- 备份 ----

    /// <summary>正在进行的备份。卸载前创建，卸载后调用 <see cref="Complete"/>，残留处理完再调用 <see cref="Settle"/>。</summary>
    public sealed class Running
    {
        private readonly AppBackupStore _store;
        private readonly InstalledApp _app;
        private readonly string _id = DateTime.Now.ToString("yyyyMMdd-HHmmss-fff", CultureInfo.InvariantCulture);
        private readonly HashSet<string> _stored = new(StringComparer.OrdinalIgnoreCase);
        /// <summary>用硬链接保存的文件。打开着不许别人写入，直到卸载结束，原文件改不了，备份才不会跟着变。</summary>
        private readonly Dictionary<string, FileStream> _locked = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _unsaved = [];
        private readonly HashSet<string> _pool = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<string> _poolFolders = [];
        private readonly List<string> _folders = [];
        private readonly List<string> _taskFiles = [];
        private readonly List<(string, string)> _permissions = [];
        private readonly Dictionary<string, FileAttributes> _attributes = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _drives = new(StringComparer.OrdinalIgnoreCase);
        private List<LeftoverItem> _items = [];
        private HashSet<string> _listing = [];
        private List<ExternalPackage> _packages = [];
        private RegistryTree _registry = null!;
        private SavedApp? _saved;
        private readonly Action<long, long>? _progress;
        private readonly System.Diagnostics.Stopwatch _reported = System.Diagnostics.Stopwatch.StartNew();
        private long _done, _total;

        internal Running(AppBackupStore store, InstalledApp app, Action<long, long>? progress) => (_store, _app, _progress) = (store, app, progress);

        private string Folder => Path.Combine(_store.root, _id);
        private string Stored(string path) => Path.Combine(_store.FilesOn(_id, path[..1]), path[3..]);
        public int FileCount => _stored.Count - _pool.Count;

        internal void Create(IReadOnlyCollection<InstalledApp> installed, IEnumerable<LeftoverItem> recorded, CancellationToken ct)
        {
            var (layout, guard) = (_store.layout, _store.guard);
            _store.Prepare(Folder, _store.root);
            var watch = System.Diagnostics.Stopwatch.StartNew();
            _registry = RegistryTree.Read(_store.RegistryRoots, ct);
            var registryTime = watch.Elapsed.TotalSeconds;
            _packages = ExternalPackages.List();

            var scanner = new LeftoverScanner(layout, guard);
            _items = scanner.Scan(_app, installed, ct).Concat(recorded).Where(i => i.Confidence == Confidence.High).ToList();
            var known = scanner.GetInstallDirectory(_app) is { } dir && Directory.Exists(dir) ? dir : null;
            var installDir = known is not null && guard.CanDeleteFolder(known) ? known : null;
            var parts = InstallerFiles(ct);
            if (installDir is null && parts.Count == 0)
                throw new BackupException(known is not null ? "它的安装目录是受保护的系统位置" : "找不到它的程序文件装在哪里");

            var folders = _items.Where(i => i.Kind == LeftoverKind.Folder).Select(i => i.Path).Append(installDir).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Where(Directory.Exists).ToList();
            var files = _items.Where(i => i.Kind == LeftoverKind.File).Select(i => i.Path).Concat(parts).Where(File.Exists).ToList();
            Measure(folders, files, ct);
            foreach (var folder in folders)
            {
                _folders.Add(folder);
                AddFolder(folder, int.MaxValue, false, ct);
            }
            foreach (var file in files) { ct.ThrowIfCancellationRequested(); Add(file, false); }

            // 下面这些不必判断归属：先全部留一份，卸载后仍在原处的再丢掉。
            foreach (var menu in layout.StartMenus) AddPool(menu, int.MaxValue, ct);
            foreach (var link in LeftoverScanner.EnumerateShortcuts(layout).Concat(layout.Desktops.SelectMany(FileTree.Children).Select(f => f.FullName).Where(f => f.EndsWith(".url", StringComparison.OrdinalIgnoreCase))))
                AddToPool(link);
            var cache = Path.Combine(layout.Windows, "Installer");
            AddPool(cache, 1, ct);
            foreach (var icons in FileTree.Directories(cache).Where(d => d.Name.StartsWith('{'))) AddPool(icons.FullName, 1, ct);
            AddPool(Path.Combine(layout.ProgramData, "Package Cache"), int.MaxValue, ct);
            AddPool(Path.Combine(layout.Local, "Package Cache"), int.MaxValue, ct);

            foreach (var entry in PersistenceScanner.Scan(layout).Where(e => e.Kind == LeftoverKind.ScheduledTask))
            {
                if (LeftoverRemover.TaskFile(layout, entry.Name) is not { } task || !File.Exists(task)) continue;
                Directory.CreateDirectory(Path.Combine(Folder, "tasks"));
                File.Copy(task, TaskCopy(_taskFiles.Count));
                _taskFiles.Add(entry.Name);
            }
            _listing = Listing(ct);
            Log.Info($"完整备份 {_app.Name}：读取注册表 {registryTime:0.0} 秒，复制 {PathUtil.FormatSize(_done)} 等文件 {watch.Elapsed.TotalSeconds - registryTime:0.0} 秒");
        }

        private string TaskCopy(int index) => Path.Combine(Folder, "tasks", index.ToString(CultureInfo.InvariantCulture) + ".xml");

        private void AddPool(string folder, int depth, CancellationToken ct)
        {
            if (!Directory.Exists(folder)) return;
            _poolFolders.Add(folder);
            AddFolder(folder, depth, true, ct);
        }

        private void AddToPool(string file)
        {
            if (_stored.Contains(file)) return;
            if (Add(file, true)) _pool.Add(file);
            else _unsaved.Add(file);
        }

        private void AddFolder(string folder, int depth, bool pool, CancellationToken ct)
        {
            ct.ThrowIfCancellationRequested();
            FileSystemInfo[] children;
            try { children = new DirectoryInfo(Long(folder)).GetFileSystemInfos(); }
            catch (Exception e) when (pool && e is IOException or UnauthorizedAccessException) { return; }
            if (!pool)
            {
                Directory.CreateDirectory(Long(Stored(folder)));
                _drives.Add(folder[..1].ToUpperInvariant());
                SavePermissions(folder, true);
                SaveAttributes(folder);
            }
            foreach (var child in children)
            {
                var path = Short(child.FullName);
                if (FileTree.IsLink(child) && child is DirectoryInfo) continue;
                if (child is DirectoryInfo) { if (depth > 1) AddFolder(path, depth - 1, pool, ct); }
                else if (pool) AddToPool(path);
                else { ct.ThrowIfCancellationRequested(); Add(path, false); }
            }
        }

        private bool Add(string path, bool optional)
        {
            if (!_stored.Add(path)) { _pool.Remove(path); return true; }
            _drives.Add(path[..1].ToUpperInvariant());
            var target = Stored(path);
            try
            {
                SaveAttributes(path);
                if (Path.GetPathRoot(target)![0] is var letter && !_store.RootOn(letter.ToString()).Equals(_store.root, StringComparison.OrdinalIgnoreCase))
                    _store.Prepare(Path.Combine(_store.RootOn(letter.ToString()), _id), _store.RootOn(letter.ToString()));
                Directory.CreateDirectory(Long(Path.GetDirectoryName(target)!));
                var source = new FileInfo(Long(path));
                // 硬链接和原文件是同一份内容，原文件被改写时备份会跟着变，算不上快照，所以要还原的文件一律复制。
                // 只有顺带留一份的大安装包（所有软件的都在这里，动辄几个 GB）才用硬链接，并且锁住不让改写。
                if (optional && source.Length > LinkAbove && Link(path, target)) return true;
                if (optional && source.Length > 16 << 20) throw new IOException("无法建立硬链接");
                if (source.Length > 1 << 20) _store.RequireSpace(target[..1], source.Length);
                Copy(source, target);
                if (!optional) Advance(source.Length);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                _stored.Remove(path);
                if (optional) return false;
                throw new BackupException(e.HResult switch
                {
                    DiskFull => $"{target[..1]} 盘空间不够",
                    SharingViolation or LockViolation => $"{path} 正在使用，请先退出这个软件或停止它的服务",
                    _ => $"读不到 {path}（{e.Message}）",
                });
            }
        }

        private bool Link(string path, string target)
        {
            if (!NativeMethods.CreateHardLinkW(Long(target), Long(path), IntPtr.Zero)) return false;
            try
            {
                // 共享方式按文件算，不分是哪个名字：从备份这边打开，原位置的名字仍可以删除，但谁都不能写入。
                _locked[path] = new FileStream(Long(target), FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, 1);
                return true;
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                DeleteFile(target, path);
                return false;
            }
        }

        private void Unlock()
        {
            foreach (var file in _locked.Values) file.Dispose();
            _locked.Clear();
        }

        private void Copy(FileInfo source, string target)
        {
            if (FileTree.IsLink(source))
            {
                // 符号链接按链接复制，不跟到它指向的文件；去重、云端占位等其他特殊文件会读出真正的内容。
                if (!NativeMethods.CopyFileExW(source.FullName, Long(target), IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, NativeMethods.COPY_FILE_COPY_SYMLINK))
                {
                    var error = System.Runtime.InteropServices.Marshal.GetLastWin32Error();
                    // 套接字之类没有内容的特殊文件不能复制，留下它本身即可。
                    if (source.Length > 0 || !NativeMethods.CreateHardLinkW(Long(target), source.FullName, IntPtr.Zero)) throw new IOException(new System.ComponentModel.Win32Exception(error).Message, unchecked((int)0x80070000) | error);
                }
                if (FileTree.IsLink(new FileInfo(Long(target)))) return;
            }
            for (var attempt = 0; ; attempt++)
            {
                // 刚结束的进程要过一会儿才放开文件。
                try { if (!FileTree.IsLink(source)) File.Copy(source.FullName, Long(target), true); break; }
                catch (IOException e) when (attempt < 5 && e.HResult is SharingViolation or LockViolation) { Thread.Sleep(200); }
            }
            // 复制不会带上创建时间和单独设置过的权限。
            var readOnly = source.IsReadOnly;
            if (readOnly) File.SetAttributes(Long(target), source.Attributes & ~FileAttributes.ReadOnly);
            File.SetCreationTimeUtc(Long(target), source.CreationTimeUtc);
            if (readOnly) File.SetAttributes(Long(target), source.Attributes);
            SavePermissions(Short(source.FullName), false);
        }

        /// <summary>动手前先算好要复制多少，空间不够就不开始。</summary>
        private void Measure(IEnumerable<string> folders, IEnumerable<string> files, CancellationToken ct)
        {
            var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var need = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in folders.SelectMany(f => FileTree.Walk(f, includeLinks: true)).OfType<FileInfo>().Concat(files.Select(f => new FileInfo(f))))
            {
                ct.ThrowIfCancellationRequested();
                if (!seen.Add(file.FullName) || !file.Exists) continue;
                need[file.FullName[..1]] = (need.TryGetValue(file.FullName[..1], out var sum) ? sum : 0) + file.Length;
            }
            _total = need.Values.Sum();
            foreach (var drive in need) _store.RequireSpace(drive.Key.ToUpperInvariant(), drive.Value);
        }

        private void Advance(long bytes)
        {
            _done += bytes;
            if (_progress is null || _reported.ElapsedMilliseconds < 300) return;
            _reported.Restart();
            _progress(_done, Math.Max(_done, _total));
        }

        /// <summary>原位置的文件还在，但内容和卸载前不一样了。</summary>
        /// <remarks>改写后可以把长度和修改时间都弄得和原来一样，所以逐字节比较。</remarks>
        private bool IsRewritten(string path)
        {
            if (new FileInfo(Long(path)) is not { Exists: true } now || new FileInfo(Long(Stored(path))) is not { Exists: true } old) return false;
            if (FileTree.IsLink(old)) return !FileTree.IsLink(now);
            return now.Length != old.Length || !SameContent(now.FullName, old.FullName);
        }

        /// <summary>日志，或正被运行中的程序写入的文件。这些变化和卸载程序无关。</summary>
        private static bool IsLive(string path)
        {
            if (path.EndsWith(".log", StringComparison.OrdinalIgnoreCase)) return true;
            try { using var _ = new FileStream(Long(path), FileMode.Open, FileAccess.Read, FileShare.Read); return false; }
            catch (IOException) { return true; }
            catch (UnauthorizedAccessException) { return false; }
        }

        private void SaveAttributes(string path)
        {
            var value = File.GetAttributes(Long(path)) & Special;
            if (value != 0) _attributes[path] = value;
        }

        private void SavePermissions(string path, bool folder)
        {
            try
            {
                FileSystemSecurity security = folder ? new DirectoryInfo(path).GetAccessControl(AccessControlSections.Access) : new FileInfo(path).GetAccessControl(AccessControlSections.Access);
                if (security.AreAccessRulesProtected || security.GetAccessRules(true, false, typeof(SecurityIdentifier)).Count > 0)
                    _permissions.Add((path, security.GetSecurityDescriptorSddlForm(AccessControlSections.Access)));
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException) { /* 读不到权限时按默认权限还原 */ }
        }

        /// <summary>
        /// MSI 和 WiX 安装包往往不登记安装目录，但系统记录了每个组件的位置。组件所在文件夹里的文件都算它的。
        /// </summary>
        private List<string> InstallerFiles(CancellationToken ct)
        {
            var products = Products(_app, _registry).Select(PackGuid).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var files = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            if (products.Count == 0) return [];
            foreach (var userData in new[] { @"SOFTWARE\Microsoft\Windows\CurrentVersion\Installer\UserData" }.Select(p => new RegistryKeyRef(RegistryHive.LocalMachine, p)))
            foreach (var user in _registry.SubKeys(userData))
            {
                var components = new RegistryKeyRef(userData.Hive, $@"{userData.Path}\{user}\Components");
                foreach (var component in _registry.Children(components))
                foreach (var value in component.Where(v => products.Contains(v.Name)))
                {
                    ct.ThrowIfCancellationRequested();
                    // 共享文件的第二个字符会写成问号，例如 C?\Windows\…；注册表组件以数字开头。
                    if (value.Text is not { Length: > 3 } text || !Compat.IsAsciiLetter(text[0]) || text[1] is not (':' or '?')) continue;
                    if (PathUtil.Normalize(text[0] + ":" + text[2..]) is not { } path) continue;
                    if (File.Exists(path)) files.Add(path);
                    var folder = Directory.Exists(path) ? path : Path.GetDirectoryName(path)!;
                    if (_store.guard.CanDeleteFolder(folder))
                        foreach (var file in FileTree.Children(folder).OfType<FileInfo>().Where(f => !FileTree.IsLink(f))) files.Add(file.FullName);
                }
            }
            return files.ToList();
        }

        /// <summary>重点位置现在有哪些文件，用来发现卸载程序还删了什么。</summary>
        private HashSet<string> Listing(CancellationToken ct)
        {
            var layout = _store.layout;
            var list = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            foreach (var folder in new[] { "System32", @"System32\drivers", "SysWOW64", "Fonts" })
            foreach (var file in FileTree.Children(Path.Combine(layout.Windows, folder)).OfType<FileInfo>()) list.Add(file.FullName);
            foreach (var program in InstallSnapshot.InstallRoots(layout))
            foreach (var entry in FileTree.Walk(program, maxDepth: 1)) { ct.ThrowIfCancellationRequested(); if (!entry.FullName.Contains(@"\WindowsApps")) list.Add(entry.FullName); }
            return list;
        }

        /// <summary>软件原封未动：卸载条目和当时保存的每个文件都还在，内容也没有改写。只要有一个文件不同，备份就有用。</summary>
        public bool IsUntouched => _app.RegistryKey?.Exists() != false && _folders.All(Directory.Exists)
            && _stored.Where(f => !_pool.Contains(f)).All(f => File.Exists(Long(f)))
            && _stored.Where(f => !_pool.Contains(f)).All(f => !IsRewritten(f) || IsLive(f));

        /// <summary>卸载结束后调用：对照注册表，丢掉用不上的部分，写入清单。</summary>
        public SavedApp Complete()
        {
            try { return Finish(); }
            finally { Unlock(); }
        }

        private SavedApp Finish()
        {
            var (removed, changed) = _registry.Compare(_items);
            RegistryTree.Save(Path.Combine(Folder, RegistryFile), removed);
            _registry = null!;

            // 先认清哪些还在再解锁：已经删掉的只剩备份里这一个名字，解锁后也没有别人能改到。
            var untouched = _pool.Where(f => File.Exists(Long(f))).ToList();
            Unlock();
            // 有的文件系统要等没人打开时才真正删除，所以解锁后再确认一次。
            foreach (var file in untouched.Where(f => File.Exists(Long(f))))
            {
                DeleteFile(Stored(file), file);
                _stored.Remove(file);
                _pool.Remove(file);
            }
            foreach (var folder in _poolFolders) RemoveEmpty(Stored(folder));

            var now = Listing(CancellationToken.None);
            var missing = _listing.Where(p => !now.Contains(p) && !_stored.Contains(p) && !_stored.Any(s => PathUtil.IsInside(s, p)) && !Directory.Exists(Long(Stored(p))))
                .OrderBy(p => p, StringComparer.OrdinalIgnoreCase).ToList();
            missing.AddRange(_unsaved.Where(f => !File.Exists(Long(f))));
            var rewritten = _stored.Where(IsRewritten).Select(f => (Path: f, Hash: Sha256(f))).Where(r => r.Hash.Length > 0).ToList();

            var registered = _packages.Count > 0 ? ExternalPackages.List().Select(p => p.FullName).ToHashSet() : [];
            var packages = _packages.Where(p => !registered.Contains(p.FullName)).ToList();
            foreach (var package in packages.Where(p => ExternalPackages.FindFile(Stored(p.Folder), p.Name) is null).ToList())
            {
                packages.Remove(package);
                missing.Add($"右键菜单组件 {package.Name}");
            }

            var owned = _items.Where(i => i.Kind == LeftoverKind.ScheduledTask).Select(i => i.Path).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var tasks = new List<string>();
            for (var i = 0; i < _taskFiles.Count; i++)
            {
                var gone = LeftoverRemover.TaskFile(_store.layout, _taskFiles[i]) is { } task && !File.Exists(task);
                if (gone || owned.Contains(_taskFiles[i])) tasks.Add($"{i}|{_taskFiles[i]}");
                else File.Delete(TaskCopy(i));
            }

            _saved = new SavedApp
            {
                Folder = Folder, Name = _app.Name, AppVersion = _app.Version, Time = DateTime.Now, Settled = DateTime.Now, Entry = _app.RegistryKey, Drives = _drives.OrderBy(d => d).ToList(),
                Partial = _app.RegistryKey?.Exists() == true, Tasks = tasks, Changed = changed, Permissions = _permissions, Packages = packages,
                Attributes = _attributes.Where(a => _stored.Contains(a.Key) || Directory.Exists(Long(Stored(a.Key)))).Select(a => (a.Key, a.Value)).ToList(), Missing = missing, Rewritten = rewritten, FileCount = _stored.Count,
                SizeBytes = _stored.Sum(f => new FileInfo(Long(Stored(f))) is { Exists: true } info ? info.Length : 0), KeyCount = removed.Count,
                HasService = removed.Any(k => k.Key.Path.StartsWith(@"SYSTEM\CurrentControlSet\Services\", StringComparison.OrdinalIgnoreCase)
                                              && !k.Key.Path.Contains(@"\SharedAccess\", StringComparison.OrdinalIgnoreCase)),
            };
            _store.Write(_saved);
            return _saved;
        }

        /// <summary>
        /// 残留处理完后调用。软件其实没有卸载时删掉备份。
        /// </summary>
        /// <returns>备份是否保留。</returns>
        public bool Settle()
        {
            if (_saved is null) return false;
            if (IsUntouched)
            {
                Discard();
                return false;
            }
            _store.Write(_saved = _saved with { Partial = _saved.Partial && _app.RegistryKey?.Exists() == true, Settled = DateTime.Now });
            return true;
        }

        public void Discard()
        {
            Unlock();
            _store.DeleteFiles(_id, _drives);
        }
    }

    /// <exception cref="BackupException">备份不完整，此时不会留下任何内容。</exception>
    public Running Create(InstalledApp app, IReadOnlyCollection<InstalledApp> installed, IEnumerable<LeftoverItem> recorded, CancellationToken ct = default, Action<long, long>? progress = null)
    {
        var running = new Running(this, app, progress);
        try
        {
            running.Create(installed, recorded, ct);
            return running;
        }
        catch (Exception e)
        {
            try { running.Discard(); }
            catch (Exception inner) when (inner is IOException or UnauthorizedAccessException) { Log.Warn($"未完成的备份没有删干净：{inner.Message}"); }
            if (e is IOException or UnauthorizedAccessException or OutOfMemoryException) throw new BackupException(e.Message);
            throw;
        }
    }

    private static readonly Regex Guid = new(@"\{[0-9A-Fa-f]{8}(-[0-9A-Fa-f]{4}){3}-[0-9A-Fa-f]{12}\}", RegexOptions.Compiled);

    /// <summary>程序对应的 MSI 产品。WiX 合集包含多个产品，从依赖登记里找出来。</summary>
    internal static List<string> Products(InstalledApp app, RegistryTree registry)
    {
        var id = Guid.Match($"{app.KeyName} {(app.IsMsi || UninstallCommandBuilder.Detect(app) == InstallerType.Msi ? app.UninstallString : "")}").Value;
        if (id.Length == 0) return [];
        var products = new List<string> { id };
        foreach (var hive in new[] { RegistryHive.LocalMachine, RegistryHive.CurrentUser })
        {
            var root = new RegistryKeyRef(hive, @"SOFTWARE\Classes\Installer\Dependencies");
            foreach (var provider in registry.SubKeys(root))
            {
                var key = new RegistryKeyRef(hive, $@"{root.Path}\{provider}");
                if (!registry.SubKeys(new RegistryKeyRef(hive, key.Path + @"\Dependents")).Contains(id, StringComparer.OrdinalIgnoreCase)) continue;
                if (registry.Values(key).FirstOrDefault(v => v.Name is "").Text is { } text && Guid.Match(text) is { Success: true } product) products.Add(product.Value);
            }
        }
        return products;
    }

    /// <summary>MSI 在注册表里使用的产品代码写法：前三段整体倒序，后两段每两个字符对调。</summary>
    internal static string PackGuid(string guid)
    {
        var hex = guid.Trim('{', '}').Replace("-", "");
        static string Reverse(string s) => new(s.Reverse().ToArray());
        return Reverse(hex[..8]) + Reverse(hex[8..12]) + Reverse(hex[12..16]) + string.Concat(Enumerable.Range(0, 8).Select(i => Reverse(hex.Substring(16 + i * 2, 2))));
    }

    // ---- 列出与还原 ----

    public List<SavedApp> Load()
    {
        var list = new List<SavedApp>();
        if (!IsTrusted(root))
        {
            if (Directory.Exists(root)) Log.Warn($"完整备份目录的所有者不是管理员，已忽略：{root}");
            return list;
        }
        foreach (var folder in FileTree.Directories(root))
        {
            try { if (File.Exists(Path.Combine(folder.FullName, Manifest))) list.Add(Read(folder.FullName)); }
            catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException) { Log.Warn($"完整备份无法读取：{folder.Name}：{e.Message}"); }
        }
        return list.OrderByDescending(s => s.Time).ToList();
    }

    /// <summary>现在能不能还原，不能时给出原因。</summary>
    public static string? Problem(SavedApp app) => app.Restored ? "已经还原过" : !app.Partial && app.Entry?.Exists() == true ? "这个软件现在还装着，或者已经重新安装" : null;

    /// <summary>把软件放回去。原位置已有的文件和注册表值都不覆盖，只换回卸载程序改写过、之后没再变动的文件。没成功的部分可以再次还原。</summary>
    public AppRestoreResult Restore(SavedApp app)
    {
        if (Problem(app) is { } problem) return new(0, 0, [problem], false);
        var registry = RegistryTree.Load(Path.Combine(app.Folder, RegistryFile));
        var failed = new List<string>();
        int files = 0, kept = 0;
        var permissions = app.Permissions.GroupBy(p => p.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Sddl, StringComparer.OrdinalIgnoreCase);
        var attributes = app.Attributes.GroupBy(a => a.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Value, StringComparer.OrdinalIgnoreCase);
        var rewritten = app.Rewritten.GroupBy(r => r.Path, StringComparer.OrdinalIgnoreCase).ToDictionary(g => g.Key, g => g.First().Hash, StringComparer.OrdinalIgnoreCase);
        // 1.8.1 的备份里可能有已经变质的安装包，不能当作原来的文件放回去。
        var altered = app.Missing.Where(m => m.EndsWith(Altered, StringComparison.Ordinal)).Select(m => m[..^Altered.Length]).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var drive in app.Drives)
        {
            var from = FilesOn(app.Id, drive);
            if (!Directory.Exists(from) || !IsTrusted(RootOn(drive))) { failed.Add($"{drive} 盘上的备份文件不见了"); continue; }
            Put(from, drive + ":");
        }

        foreach (var package in app.Packages)
            if (ExternalPackages.Register(package) is { Length: > 0 } error) failed.Add($"右键菜单组件 {package.Name}：{error}");
        // 文件都放回后再登记，免得注册表指向不存在的程序。
        failed.AddRange(RegistryTree.Apply(registry));
        failed.AddRange(RegistryTree.Apply(app.Changed));
        foreach (var task in app.Tasks)
        {
            var cut = task.IndexOf('|');
            var name = task[(cut + 1)..];
            if (cut < 1 || !task[..cut].All(char.IsDigit) || LeftoverRemover.TaskFile(layout, name) is not { } file) { failed.Add($"计划任务 {name}：位置受保护"); continue; }
            if (File.Exists(file)) continue;
            var code = SystemTool.Run("schtasks.exe", "/create", "/tn", name, "/xml", Path.Combine(app.Folder, "tasks", task[..cut] + ".xml"));
            if (!File.Exists(file)) failed.Add($"计划任务 {name}：schtasks.exe 返回 {code}");
        }
        RegistryNative.NotifyChanged();

        Write(app with { Restored = failed.Count == 0, Partial = failed.Count > 0 });
        Log.Info($"还原 {app.Name}：放回 {files} 个文件，{kept} 个已存在，{failed.Count} 项失败");
        foreach (var line in failed.Take(50)) Log.Warn($"没有还原：{line}");
        return new(files, kept, failed, app.HasService);

        void SetAttributes(string path)
        {
            if (!attributes.TryGetValue(path, out var value)) return;
            var now = File.GetAttributes(Long(path));
            if ((now & Special) != value) File.SetAttributes(Long(path), now & ~Special | value);
        }

        void Put(string source, string target)
        {
            FileSystemInfo[] children;
            try
            {
                if (!Directory.Exists(Long(target + "\\")))
                {
                    Directory.CreateDirectory(Long(target));
                    if (permissions.TryGetValue(target, out var sddl)) SetPermissions(target, sddl, true);
                    SetAttributes(target);
                }
                children = new DirectoryInfo(Long(source)).GetFileSystemInfos();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{target}：{e.Message}"); return; }
            foreach (var child in children)
            {
                var path = $@"{target}\{child.Name}";
                if (child is DirectoryInfo) { Put(Short(child.FullName), path); continue; }
                if (altered.Contains(path)) continue;
                try
                {
                    if (File.Exists(Long(path)))
                    {
                        if (!rewritten.TryGetValue(path, out var hash) || hash.Length == 0 || Sha256(path) != hash) { kept++; continue; }
                        var now = new FileInfo(Long(path));
                        if (now.IsReadOnly) now.IsReadOnly = false;
                        now.Delete();
                    }
                    File.Move(child.FullName, Long(path));
                    files++;
                    if (FileTree.IsLink(child)) continue;
                    if (permissions.TryGetValue(path, out var sddl)) SetPermissions(path, sddl, false);
                    else Inherit(path);
                    SetAttributes(path);
                }
                catch (Exception e) when (e is IOException or UnauthorizedAccessException) { failed.Add($"{path}：{e.Message}"); }
            }
        }
    }

    /// <summary>读不到时返回空。</summary>
    private static string Sha256(string path)
    {
        try
        {
            using var hash = System.Security.Cryptography.SHA256.Create();
            using var stream = OpenShared(Long(path));
            return BitConverter.ToString(hash.ComputeHash(stream)).Replace("-", "");
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return ""; }
    }

    private static FileStream OpenShared(string path) => new(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, FileOptions.SequentialScan);

    /// <summary>两个长度相同的文件内容是否一样。读不到时当作不一样，宁可多留一份备份。</summary>
    private static bool SameContent(string first, string second)
    {
        try
        {
            using var a = OpenShared(first);
            using var b = OpenShared(second);
            byte[] x = new byte[1 << 18], y = new byte[1 << 18];
            while (true)
            {
                int n = Fill(a, x), m = Fill(b, y);
                if (n != m) return false;
                for (var i = 0; i < n; i++) if (x[i] != y[i]) return false;
                if (n < x.Length) return true;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }

        static int Fill(FileStream stream, byte[] buffer)
        {
            var total = 0;
            while (total < buffer.Length && stream.Read(buffer, total, buffer.Length - total) is > 0 and var read) total += read;
            return total;
        }
    }

    /// <summary>硬链接与原文件共用属性。去掉只读才能删除，删完要还给原文件。</summary>
    private static void DeleteFile(string stored, string original)
    {
        var attributes = File.GetAttributes(Long(stored));
        if ((attributes & FileAttributes.ReadOnly) == 0) { File.Delete(Long(stored)); return; }
        FileAttributes? before = File.Exists(Long(original)) ? File.GetAttributes(Long(original)) : null;
        File.SetAttributes(Long(stored), attributes & ~FileAttributes.ReadOnly);
        File.Delete(Long(stored));
        if (before is { } value && File.GetAttributes(Long(original)) != value) File.SetAttributes(Long(original), value);
    }

    private static void SetPermissions(string path, string sddl, bool folder)
    {
        try
        {
            FileSystemSecurity security = folder ? new DirectorySecurity() : new FileSecurity();
            security.SetSecurityDescriptorSddlForm(sddl, AccessControlSections.Access);
            if (security is DirectorySecurity rules) new DirectoryInfo(path).SetAccessControl(rules);
            else new FileInfo(path).SetAccessControl((FileSecurity)security);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException) { Log.Warn($"权限没有还原：{path}：{e.Message}"); }
    }

    /// <summary>移动文件会带着原来位置继承的权限，重新按现在所在的文件夹计算。</summary>
    private static void Inherit(string file)
    {
        try
        {
            var info = new FileInfo(file);
            var security = info.GetAccessControl(AccessControlSections.Access);
            security.SetAccessRuleProtection(security.AreAccessRulesProtected, true);
            info.SetAccessControl(security);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException or NotSupportedException) { /* 内容已经放回，权限沿用原来的 */ }
    }

    // ---- 删除 ----

    public void Delete(SavedApp app)
    {
        if (!PathUtil.Same(Path.GetDirectoryName(app.Folder)!, root)) throw new InvalidOperationException("不是备份目录");
        DeleteFiles(app.Id, app.Drives);
    }

    /// <summary>删除过期的备份。<paramref name="days"/> 为 0 表示一直保留。</summary>
    public int Purge(int days, DateTime now)
    {
        // 备份中途断电或被结束时会留下没有清单的文件夹。
        foreach (var folder in IsTrusted(root) ? FileTree.Directories(root).Where(d => !File.Exists(Path.Combine(d.FullName, Manifest)) && d.CreationTime < now.AddDays(-1)).ToList() : [])
        {
            try { DeleteFiles(folder.Name, InstallSnapshot.FixedDrives().Select(d => d[..1])); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"未完成的备份没有删除：{folder.Name}：{e.Message}"); }
        }
        if (days <= 0) return 0;
        var old = Load().Where(a => a.Time < now.AddDays(-days)).ToList();
        foreach (var app in old)
        {
            try { Delete(app); Log.Info($"完整备份已过期，自动删除：{app.Name}"); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"过期的备份没有删除：{app.Name}：{e.Message}"); }
        }
        return old.Count;
    }

    private void DeleteFiles(string id, IEnumerable<string> drives)
    {
        foreach (var drive in drives.Where(d => d.Length == 1 && Compat.IsAsciiLetter(d[0])).ToList())
        {
            var files = FilesOn(id, drive);
            if (Directory.Exists(files)) DeleteTree(files, drive + ":");
            var folder = Path.Combine(RootOn(drive), id);
            if (!PathUtil.Same(RootOn(drive), root) && Directory.Exists(folder))
            {
                Directory.Delete(folder, true);
                if (FileTree.Children(RootOn(drive)).Count == 0) Directory.Delete(RootOn(drive));
            }
        }
        var main = Path.Combine(root, id);
        if (Directory.Exists(main)) Directory.Delete(main, true);
    }

    private static void DeleteTree(string folder, string original)
    {
        foreach (var child in new DirectoryInfo(Long(folder)).GetFileSystemInfos())
        {
            var path = $@"{original}\{child.Name}";
            if (child is DirectoryInfo) DeleteTree(Short(child.FullName), path);
            else DeleteFile(Short(child.FullName), path);
        }
        Directory.Delete(Long(folder));
    }

    private static void RemoveEmpty(string folder)
    {
        if (!Directory.Exists(Long(folder))) return;
        foreach (var child in new DirectoryInfo(Long(folder)).GetDirectories()) RemoveEmpty(Short(child.FullName));
        if (new DirectoryInfo(Long(folder)).GetFileSystemInfos().Length == 0) Directory.Delete(Long(folder));
    }

    // ---- 存放位置与清单 ----

    private void Prepare(string folder, string parent)
    {
        if (Directory.Exists(folder)) return;
        Directory.CreateDirectory(parent);
        if (protect)
        {
            // 只有管理员能改；当前用户可以打开查看。
            var security = new DirectorySecurity();
            security.SetOwner(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
            security.SetAccessRuleProtection(true, false);
            void Allow(SecurityIdentifier who, FileSystemRights rights) => security.AddAccessRule(new FileSystemAccessRule(who, rights,
                InheritanceFlags.ContainerInherit | InheritanceFlags.ObjectInherit, PropagationFlags.None, AccessControlType.Allow));
            Allow(new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null), FileSystemRights.FullControl);
            Allow(new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null), FileSystemRights.FullControl);
            using (var user = WindowsIdentity.GetCurrent()) if (user.User is { } sid) Allow(sid, FileSystemRights.ReadAndExecute);
            new DirectoryInfo(parent).SetAccessControl(security);
        }
        Directory.CreateDirectory(folder);
    }

    /// <summary>目录不归管理员所有，说明不是净卸建的，里面的内容不能往系统里放。</summary>
    private bool IsTrusted(string folder)
    {
        if (!Directory.Exists(folder)) return false;
        if (!protect) return true;
        try { return new DirectoryInfo(folder).GetAccessControl(AccessControlSections.Owner).GetOwner(typeof(SecurityIdentifier)) is SecurityIdentifier owner
                     && (owner.IsWellKnown(WellKnownSidType.BuiltinAdministratorsSid) || owner.IsWellKnown(WellKnownSidType.LocalSystemSid)); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return false; }
    }

    private void Write(SavedApp a) => File.WriteAllText(Path.Combine(a.Folder, Manifest), JsonText.Write(new (string, object?)[]
    {
        ("name", a.Name), ("version", a.AppVersion), ("time", a.Time.ToString("o", CultureInfo.InvariantCulture)), ("settled", a.Settled.ToString("o", CultureInfo.InvariantCulture)),
        ("hive", a.Entry?.HiveShortName ?? ""), ("key", a.Entry?.Path ?? ""),
        ("drives", a.Drives), ("tasks", a.Tasks), ("missing", a.Missing),
        ("files", a.FileCount.ToString(CultureInfo.InvariantCulture)), ("size", a.SizeBytes.ToString(CultureInfo.InvariantCulture)), ("keys", a.KeyCount.ToString(CultureInfo.InvariantCulture)),
        ("service", a.HasService), ("restored", a.Restored), ("partial", a.Partial),
        ("permissions", a.Permissions.Select(p => (object)new (string, object?)[] { ("path", p.Path), ("sddl", p.Sddl) }).ToArray()),
        ("attributes", a.Attributes.Select(p => (object)new (string, object?)[] { ("path", p.Path), ("value", ((int)p.Value).ToString(CultureInfo.InvariantCulture)) }).ToArray()),
        ("rewritten", a.Rewritten.Select(r => (object)new (string, object?)[] { ("path", r.Path), ("sha256", r.Hash) }).ToArray()),
        ("packages", a.Packages.Select(p => (object)new (string, object?)[] { ("name", p.Name), ("full", p.FullName), ("folder", p.Folder) }).ToArray()),
        ("changed", a.Changed.Select(c => (object)new (string, object?)[]
        {
            ("hive", c.Key.HiveShortName), ("key", c.Key.Path), ("name", c.Before.Name), ("before", RegistryTree.Format(c.Before)), ("after", RegistryTree.Format(c.After)),
        }).ToArray()),
    }));

    private static SavedApp Read(string folder)
    {
        var json = JsonText.Parse(File.ReadAllText(Path.Combine(folder, Manifest)));
        static RegistryKeyRef? Key(JsonObject j) => j.String("hive", "") switch
        {
            "HKLM" => new RegistryKeyRef(RegistryHive.LocalMachine, j.String("key", "")),
            "HKCU" => new RegistryKeyRef(RegistryHive.CurrentUser, j.String("key", "")),
            _ => null,
        };
        static long Number(JsonObject j, string name) => long.TryParse(j.String(name, "0"), NumberStyles.None, CultureInfo.InvariantCulture, out var n) ? n : 0;
        static DateTime? When(JsonObject j, string name) => DateTime.TryParse(j.String(name, ""), CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind, out var t) ? t : null;
        var time = When(json, "time") ?? Directory.GetCreationTime(folder);
        return new SavedApp
        {
            Folder = folder, Name = json.String("name", ""), AppVersion = json.String("version", ""),
            Time = time, Settled = When(json, "settled") ?? time,
            Entry = Key(json), Drives = json.Strings("drives").Where(d => d.Length == 1 && Compat.IsAsciiLetter(d[0])).ToList(), Tasks = json.Strings("tasks").ToList(), Missing = json.Strings("missing").ToList(),
            FileCount = (int)Number(json, "files"), SizeBytes = Number(json, "size"), KeyCount = (int)Number(json, "keys"),
            HasService = json.Bool("service", false), Restored = json.Bool("restored", false), Partial = json.Bool("partial", false),
            Permissions = json.Objects("permissions").Select(p => (p.String("path"), p.String("sddl"))).ToList(),
            Attributes = json.Objects("attributes").Select(p => (p.String("path"), (FileAttributes)Number(p, "value") & Special)).ToList(),
            Rewritten = json.Objects("rewritten").Select(p => (p.String("path"), p.String("sha256", ""))).ToList(),
            Packages = json.Objects("packages").Select(p => new ExternalPackage(p.String("name"), p.String("full"), p.String("folder"))).ToList(),
            Changed = json.Objects("changed").Select(c => new ChangedValue(Key(c) ?? throw new FormatException("备份清单的格式不对"),
                RegistryTree.Parse(c.String("name", ""), c.String("before")), RegistryTree.Parse(c.String("name", ""), c.String("after")))).ToList(),
        };
    }
}
