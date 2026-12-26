using System.Globalization;
using System.Text;
using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>删除注册表内容前导出为标准 .reg 文件，双击即可恢复。</summary>
public static class RegistryBackup
{
    public static string Export(RegistryKeyRef keyRef, string? valueName = null)
    {
        var sb = new StringBuilder("Windows Registry Editor Version 5.00\r\n");
        using var key = keyRef.Open() ?? throw new IOException($"注册表项不存在：{keyRef}");
        if (valueName is null) WriteKey(sb, key, keyRef.FullPath);
        else
        {
            sb.Append($"\r\n[{keyRef.FullPath}]\r\n");
            WriteValue(sb, key, valueName);
        }
        return sb.ToString();
    }

    public static void Save(RegistryKeyRef keyRef, string? valueName, string file) =>
        File.WriteAllText(file, Export(keyRef, valueName), Encoding.Unicode);

    private static void WriteKey(StringBuilder sb, RegistryKey key, string path)
    {
        sb.Append($"\r\n[{path}]\r\n");
        foreach (var name in key.GetValueNames()) WriteValue(sb, key, name);
        foreach (var name in key.GetSubKeyNames())
        {
            using var sub = key.OpenSubKey(name);
            if (sub is not null) WriteKey(sb, sub, $@"{path}\{name}");
        }
    }

    private static void WriteValue(StringBuilder sb, RegistryKey key, string name)
    {
        var value = key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames);
        if (value is null) return;
        sb.Append(name.Length == 0 ? "@" : $"\"{Escape(name)}\"").Append('=');
        var kind = key.GetValueKind(name);
        switch (kind)
        {
            // 含换行的字符串在 .reg 文本格式里会被截断，改用十六进制。
            case RegistryValueKind.String when value is string s && s.IndexOfAny(['\r', '\n', '\0']) < 0:
                sb.Append($"\"{Escape(s)}\"");
                break;
            case RegistryValueKind.String: Hex(sb, 1, Utf16((string)value)); break;
            case RegistryValueKind.ExpandString: Hex(sb, 2, Utf16((string)value)); break;
            case RegistryValueKind.MultiString: Hex(sb, 7, Encoding.Unicode.GetBytes(string.Concat(((string[])value).Select(s => s + "\0")) + "\0")); break;
            case RegistryValueKind.DWord: sb.Append("dword:").Append(((int)value).ToString("x8", CultureInfo.InvariantCulture)); break;
            case RegistryValueKind.QWord: Hex(sb, 11, BitConverter.GetBytes((long)value)); break;
            case RegistryValueKind.Binary: Hex(sb, null, (byte[])value); break;
            default: Hex(sb, 0, value as byte[] ?? []); break;
        }
        sb.Append("\r\n");
    }

    private static byte[] Utf16(string s) => Encoding.Unicode.GetBytes(s + "\0");
    private static string Escape(string s) => s.Replace(@"\", @"\\").Replace("\"", "\\\"");

    private static void Hex(StringBuilder sb, int? type, byte[] data)
    {
        sb.Append(type is null ? "hex:" : $"hex({type:x}):");
        sb.Append(string.Join(",", data.Select(b => b.ToString("x2", CultureInfo.InvariantCulture))));
    }
}
