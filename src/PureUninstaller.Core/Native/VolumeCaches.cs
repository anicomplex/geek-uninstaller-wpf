using System.Runtime.InteropServices;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Native;

/// <summary>Windows 磁盘清理用的组件（IEmptyVolumeCache）。旧更新、Windows.old 这类由系统管理的内容只能由它们清理，不能直接删文件。</summary>
internal static class VolumeCaches
{
    [ComImport, Guid("6E793361-73C6-11D0-8469-00AA00442901"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICallback
    {
        [PreserveSig] int ScanProgress(long used, uint flags, IntPtr status);
        [PreserveSig] int PurgeProgress(long freed, long toFree, uint flags, IntPtr status);
    }

    [ComImport, Guid("8FCE5227-04DA-11D1-A004-00805F8ABE06"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICache
    {
        [PreserveSig] int Initialize(SafeRegistryHandle key, [MarshalAs(UnmanagedType.LPWStr)] string volume, out IntPtr name, out IntPtr description, ref uint flags);
        [PreserveSig] int GetSpaceUsed(out long used, ICallback callback);
        [PreserveSig] int Purge(long toFree, ICallback callback);
        [PreserveSig] int ShowProperties(IntPtr window);
        [PreserveSig] int Deactivate(out uint flags);
    }

    [ComImport, Guid("02B7E3BA-4DB3-11D2-B2D9-00C04F8EEC8C"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface ICache2
    {
        [PreserveSig] int Initialize(SafeRegistryHandle key, [MarshalAs(UnmanagedType.LPWStr)] string volume, out IntPtr name, out IntPtr description, ref uint flags);
        [PreserveSig] int GetSpaceUsed(out long used, ICallback callback);
        [PreserveSig] int Purge(long toFree, ICallback callback);
        [PreserveSig] int ShowProperties(IntPtr window);
        [PreserveSig] int Deactivate(out uint flags);
        [PreserveSig] int InitializeEx(SafeRegistryHandle key, [MarshalAs(UnmanagedType.LPWStr)] string volume, [MarshalAs(UnmanagedType.LPWStr)] string keyName, out IntPtr name, out IntPtr description, out IntPtr button, ref uint flags);
    }

    [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
    private sealed class Callback(CancellationToken ct, Action<int>? percent) : ICallback
    {
        private const int Ok = 0, Abort = unchecked((int)0x80004004);
        public int ScanProgress(long used, uint flags, IntPtr status) => ct.IsCancellationRequested ? Abort : Ok;
        public int PurgeProgress(long freed, long toFree, uint flags, IntPtr status)
        {
            var total = freed + toFree;
            if (total > 0 && freed >= 0) percent?.Invoke((int)Math.Min(100, freed * 100 / total));
            return ct.IsCancellationRequested ? Abort : Ok;
        }
    }

    /// <summary>可以释放的字节数。这台电脑没有这个组件、或组件报告出错时返回 0。</summary>
    public static long Measure(string name, CancellationToken ct) => Use(name, cache =>
    {
        var code = cache.GetSpaceUsed(out var used, new Callback(ct, null));
        ct.ThrowIfCancellationRequested();
        if (code < 0) Services.Log.Warn($"磁盘清理组件 {name} 无法统计大小：0x{code:X8}");
        return code < 0 ? 0 : Math.Max(0, used);
    });

    /// <returns>清理前的字节数；组件报告失败时为 -1。</returns>
    public static long Purge(string name, CancellationToken ct, Action<int>? percent) => Use(name, cache =>
    {
        // 按接口约定，清理之前要先在同一个对象上统计一次
        if (cache.GetSpaceUsed(out var used, new Callback(ct, null)) < 0) return -1;
        var code = cache.Purge(used, new Callback(ct, percent));
        if (code < 0) Services.Log.Warn($"磁盘清理组件 {name} 清理失败：0x{code:X8}");
        return code < 0 ? -1 : used;
    });

    private static long Use(string name, Func<ICache, long> work) => ShellLink.RunSta(() =>
    {
        using var key = new RegistryKeyRef(RegistryHive.LocalMachine, @"SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\" + name).Open();
        if (key?.GetValue("") is not string text || !Guid.TryParse(text, out var clsid)) return 0L;
        object? instance = null;
        var pointers = new List<IntPtr>();
        try
        {
            instance = Activator.CreateInstance(Type.GetTypeFromCLSID(clsid, true)!);
            var volume = Path.GetPathRoot(Services.SystemLayout.Current.Windows)!;
            uint flags = 0;
            int code;
            IntPtr title, description;
            if (instance is ICache2 second)
            {
                code = second.InitializeEx(key.Handle, volume, name, out title, out description, out var button, ref flags);
                pointers.Add(button);
            }
            else if (instance is ICache first) code = first.Initialize(key.Handle, volume, out title, out description, ref flags);
            else return 0L;
            pointers.AddRange([title, description]);
            // S_FALSE 表示没有可清理的内容
            if (code != 0) return 0L;
            var cache = (ICache)instance;
            try { return work(cache); }
            finally { cache.Deactivate(out _); }
        }
        catch (Exception e) when (e is COMException or InvalidCastException or FileNotFoundException or UnauthorizedAccessException)
        {
            Services.Log.Warn($"磁盘清理组件 {name} 无法使用：{e.Message}");
            return 0L;
        }
        finally
        {
            foreach (var p in pointers) Marshal.FreeCoTaskMem(p);
            if (instance is not null) Marshal.FinalReleaseComObject(instance);
        }
    });
}
