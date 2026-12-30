using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32;

namespace PureUninstaller.Core.Native;

/// <summary>一个注册表值的原始内容。保留原始字节，还原后才能一字不差。</summary>
public readonly struct RawValue(string name, int type, byte[] data)
{
    public string Name { get; } = name;
    public int Type { get; } = type;
    public byte[] Data { get; } = data;

    /// <summary>字符串类型的文字内容，其他类型返回 null。</summary>
    public string? Text => Type is 1 or 2 ? Encoding.Unicode.GetString(Data, 0, Data.Length & ~1).TrimEnd('\0') : null;
    public bool SameData(RawValue other) => Type == other.Type && Data.SequenceEqual(other.Data);
}

/// <summary>直接调用系统接口读写注册表：整棵树要读几十万个键，.NET 的封装慢好几倍，也不保留特殊类型。</summary>
internal static class RegistryNative
{
    private const int Read = 0x20019, Write = 0x20006, Wow64 = 0x100, MoreData = 234, FileNotFound = 2;

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegOpenKeyExW(IntPtr key, string path, int options, int access, out IntPtr result);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegCreateKeyExW(IntPtr key, string path, int reserved, string? cls, int options, int access, IntPtr security, out IntPtr result, out int disposition);
    [DllImport("advapi32.dll")]
    public static extern int RegCloseKey(IntPtr key);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegEnumKeyExW(IntPtr key, int index, [Out] char[] name, ref int nameLength, IntPtr reserved, IntPtr cls, IntPtr clsLength, IntPtr time);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegEnumValueW(IntPtr key, int index, [Out] char[] name, ref int nameLength, IntPtr reserved, out int type, [Out] byte[] data, ref int dataLength);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryValueExW(IntPtr key, string name, IntPtr reserved, out int type, [Out] byte[]? data, ref int dataLength);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegSetValueExW(IntPtr key, string name, int reserved, int type, byte[] data, int length);

    [ThreadStatic] private static char[]? _name;
    [ThreadStatic] private static byte[]? _data;

    public static IntPtr Root(RegistryHive hive) => new((int)hive);

    /// <summary>打不开时返回零。</summary>
    public static IntPtr Open(IntPtr parent, string path) => RegOpenKeyExW(parent, path, 0, Read | Wow64, out var key) == 0 ? key : IntPtr.Zero;

    /// <summary>打开或新建，失败时抛出异常。</summary>
    /// <summary>ERROR_CHILD_MUST_BE_VOLATILE：临时键下面不能建永久的键。</summary>
    public const int ChildMustBeVolatile = unchecked((int)0x800703FD);

    public static IntPtr Create(IntPtr parent, string path)
    {
        var code = RegCreateKeyExW(parent, path, 0, null, 0, Read | Write | Wow64, IntPtr.Zero, out var key, out _);
        return code == 0 ? key : throw new IOException(new System.ComponentModel.Win32Exception(code).Message, unchecked((int)0x80070000) | code);
    }

    public static List<string> SubKeys(IntPtr key)
    {
        var name = _name ??= new char[16400];
        var list = new List<string>();
        for (var i = 0; ; i++)
        {
            var length = name.Length;
            if (RegEnumKeyExW(key, i, name, ref length, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero) != 0) return list;
            list.Add(new string(name, 0, length));
        }
    }

    public static List<RawValue> Values(IntPtr key)
    {
        var name = _name ??= new char[16400];
        var data = _data ??= new byte[4096];
        var list = new List<RawValue>();
        for (var i = 0; ; i++)
        {
            int length = name.Length, size = data.Length;
            var code = RegEnumValueW(key, i, name, ref length, IntPtr.Zero, out var type, data, ref size);
            for (var retry = 0; code == MoreData && retry < 8; retry++)
            {
                data = _data = new byte[Math.Max(size, data.Length * 2)];
                (length, size) = (name.Length, data.Length);
                code = RegEnumValueW(key, i, name, ref length, IntPtr.Zero, out type, data, ref size);
            }
            if (code != 0) return list;
            var copy = new byte[size];
            Buffer.BlockCopy(data, 0, copy, 0, size);
            list.Add(new RawValue(new string(name, 0, length), type, copy));
        }
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode)]
    private static extern int RegQueryInfoKeyW(IntPtr key, IntPtr cls, IntPtr clsLength, IntPtr reserved, IntPtr subKeys, IntPtr maxSubKey, IntPtr maxClass,
        IntPtr values, IntPtr maxName, IntPtr maxValue, IntPtr security, out long time);

    /// <summary>键最后一次被修改的时间，读不到时为 0。</summary>
    public static long LastWrite(IntPtr key)
    {
        var z = IntPtr.Zero;
        return RegQueryInfoKeyW(key, z, z, z, z, z, z, z, z, z, z, out var time) == 0 ? time : 0;
    }

    public static bool HasValue(IntPtr key, string name)
    {
        var size = 0;
        return RegQueryValueExW(key, name, IntPtr.Zero, out _, null, ref size) != FileNotFound;
    }

    public static void SetValue(IntPtr key, RawValue value)
    {
        var code = RegSetValueExW(key, value.Name, 0, value.Type, value.Data, value.Data.Length);
        if (code != 0) throw new IOException(new System.ComponentModel.Win32Exception(code).Message);
    }

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr SendMessageTimeoutW(IntPtr window, int message, IntPtr wParam, string lParam, int flags, int timeout, out IntPtr result);
    [DllImport("shell32.dll")]
    private static extern void SHChangeNotify(int eventId, int flags, IntPtr item1, IntPtr item2);

    /// <summary>通知系统：环境变量和文件关联有变化。</summary>
    public static void NotifyChanged()
    {
        SendMessageTimeoutW(new IntPtr(0xFFFF), 0x1A, IntPtr.Zero, "Environment", 2, 2000, out _);
        SHChangeNotify(0x08000000, 0, IntPtr.Zero, IntPtr.Zero);
    }
}
