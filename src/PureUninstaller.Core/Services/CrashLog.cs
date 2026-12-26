using System.Diagnostics.Eventing.Reader;
using System.Runtime.CompilerServices;

namespace PureUninstaller.Core.Services;

/// <summary>从 Windows 事件日志读取本程序的崩溃。单独成类：系统缺少相关组件时，只有这一部分失败。</summary>
internal static class CrashLog
{
    private const string Query = "*[System[Provider[@Name='.NET Runtime' or @Name='Application Error'] and (Level=1 or Level=2) and TimeCreated[timediff(@SystemTime) <= 2592000000]]]";

    [MethodImpl(MethodImplOptions.NoInlining)]
    public static List<(string Title, string Text)> Read()
    {
        var found = new List<(string, string)>();
        using var reader = new EventLogReader(new EventLogQuery("Application", PathType.LogName, Query) { ReverseDirection = true });
        for (var i = 0; i < 500 && found.Count < 5 && reader.ReadEvent(TimeSpan.FromSeconds(3)) is { } record; i++)
        {
            using (record)
            {
                var text = string.Join("\n", record.Properties.Select(p => p.Value?.ToString()));
                if (text.Contains("PureUninstaller", StringComparison.OrdinalIgnoreCase))
                    found.Add(($"{record.TimeCreated:yyyy-MM-dd HH:mm:ss} {record.ProviderName}", text.Length > 4000 ? text[..4000] : text));
            }
        }
        return found;
    }
}
