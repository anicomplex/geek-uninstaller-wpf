using System.Globalization;
using Microsoft.Win32;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

/// <summary>残留项的 JSON 形式，安装记录和恢复清单共用。</summary>
internal static class LeftoverJson
{
    public static IEnumerable<(string Key, object? Value)> Write(LeftoverItem i) =>
    [
        ("kind", i.Kind.ToString()), ("path", i.Path),
        ("hive", i.Key?.HiveShortName ?? ""), ("key", i.Key?.Path ?? ""), ("value", i.ValueName ?? ""),
        ("confidence", i.Confidence.ToString()), ("reason", i.Reason),
        ("size", i.SizeBytes.ToString(CultureInfo.InvariantCulture)),
    ];

    public static LeftoverItem Read(JsonObject i, string appName) => new()
    {
        Kind = i.Enum("kind", LeftoverKind.File), Path = i.String("path"),
        Key = i.String("hive", "") switch
        {
            "HKLM" => new RegistryKeyRef(RegistryHive.LocalMachine, i.String("key", "")),
            "HKCU" => new RegistryKeyRef(RegistryHive.CurrentUser, i.String("key", "")),
            _ => null,
        },
        ValueName = i.String("value", "") is { Length: > 0 } v ? v : null,
        Confidence = i.Enum("confidence", Confidence.Low), Reason = i.String("reason", ""), AppName = appName,
        SizeBytes = long.TryParse(i.String("size", "0"), out var size) ? size : 0,
    };
}
