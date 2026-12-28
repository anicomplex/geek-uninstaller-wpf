using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace PureUninstaller.Core.Native;

/// <summary>
/// 按句柄删除。临时文件夹谁都能写，而本程序有管理员权限：如果先检查路径再按路径删除，中间有人把文件夹换成目录联接，删掉的就是别处的文件。
/// 所以先独占打开，核对打开的确实是原来那个文件，再通过同一个句柄删除。
/// </summary>
internal static class VerifiedDelete
{
    [StructLayout(LayoutKind.Sequential, Pack = 4)]
    private struct FileInformation
    {
        public uint Attributes;
        public long Created, Accessed, Written;
        public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow;
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandle(SafeFileHandle file, out FileInformation info);

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern uint GetFinalPathNameByHandleW(SafeFileHandle file, StringBuilder path, uint size, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref byte value, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool SetFileInformationByHandle(SafeFileHandle file, int infoClass, ref uint value, int size);

    private const uint ReadAttributes = 0x80, Delete = 0x10000, ShareAll = 7, OpenExisting = 3, BackupSemantics = 0x02000000, OpenReparsePoint = 0x00200000;

    private static SafeFileHandle Open(string path, uint access, uint share) =>
        CreateFileW(@"\\?\" + path, access, share, IntPtr.Zero, OpenExisting, BackupSemantics | OpenReparsePoint, IntPtr.Zero);

    private static bool IsAt(SafeFileHandle file, string path)
    {
        var text = new StringBuilder(1024);
        var n = GetFinalPathNameByHandleW(file, text, (uint)text.Capacity, 0);
        if (n >= text.Capacity) n = GetFinalPathNameByHandleW(file, text = new StringBuilder((int)n + 1), n + 1, 0);
        return n > 0 && string.Equals(text.ToString(), @"\\?\" + path, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>路径上任何一级都不是链接，文件夹确实就在这个位置。</summary>
    public static bool IsRealFolder(string path)
    {
        using var handle = Open(path, ReadAttributes, ShareAll);
        return !handle.IsInvalid && GetFileInformationByHandle(handle, out var info)
            && ((FileAttributes)info.Attributes & (FileAttributes.Directory | FileAttributes.ReparsePoint)) == FileAttributes.Directory && IsAt(handle, path);
    }

    /// <summary>删除文件。正在使用、扫描后有改动、或位置已变的不删，返回 false。</summary>
    public static bool File(string path, long size, long written) => Run(path, info =>
        ((FileAttributes)info.Attributes & FileAttributes.Directory) == 0 && info.Written == written && (((long)info.SizeHigh << 32) | info.SizeLow) == size);

    /// <summary>删除空文件夹；里面还有东西时系统会拒绝。</summary>
    public static bool EmptyFolder(string path) => Run(path, info => ((FileAttributes)info.Attributes & FileAttributes.Directory) != 0);

    private static bool Run(string path, Func<FileInformation, bool> expected)
    {
        using var handle = Open(path, ReadAttributes | Delete, 0);
        if (handle.IsInvalid || !GetFileInformationByHandle(handle, out var info)) return false;
        if (((FileAttributes)info.Attributes & FileAttributes.ReparsePoint) != 0 || !expected(info) || !IsAt(handle, path)) return false;
        // 只读文件（开发工具的缓存里很多）要用新接口：DELETE | IGNORE_READONLY_ATTRIBUTE
        if (((FileAttributes)info.Attributes & FileAttributes.ReadOnly) != 0)
        {
            uint flags = 0x11;
            return SetFileInformationByHandle(handle, 21, ref flags, 4);
        }
        byte delete = 1;
        return SetFileInformationByHandle(handle, 4, ref delete, 1);
    }

    /// <summary>文件存在并且被别的程序打开着。</summary>
    public static bool IsInUse(string path)
    {
        if (!System.IO.File.Exists(path)) return false;
        using var handle = Open(path, ReadAttributes | Delete, 0);
        return handle.IsInvalid && Marshal.GetLastWin32Error() == 32;
    }

    // ---- 最近使用的文件 ----
    [DllImport("shell32.dll")]
    private static extern void SHAddToRecentDocs(uint flags, IntPtr item);

    /// <summary>按系统约定，传入空值就是清空最近使用的文件和跳转列表。</summary>
    public static void ClearRecentDocuments() => SHAddToRecentDocs(1, IntPtr.Zero);

    // ---- 回收站 ----
    [StructLayout(LayoutKind.Sequential)]
    private struct BinInfo { public int Size; public long Bytes, Count; }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHQueryRecycleBinW(string? root, ref BinInfo info);

    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern int SHEmptyRecycleBinW(IntPtr window, string? root, uint flags);

    public static (long Bytes, long Count) RecycleBin()
    {
        var info = new BinInfo { Size = Marshal.SizeOf(typeof(BinInfo)) };
        return SHQueryRecycleBinW(null, ref info) == 0 ? (info.Bytes, info.Count) : (0, 0);
    }

    /// <summary>清空当前用户在所有磁盘上的回收站，不再弹出确认。</summary>
    public static bool EmptyRecycleBin() => SHEmptyRecycleBinW(IntPtr.Zero, null, 7) == 0;
}
