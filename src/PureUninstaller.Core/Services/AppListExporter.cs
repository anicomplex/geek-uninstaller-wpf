using System.Net;
using System.Text;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Core.Services;

public static class AppListExporter
{
    /// <summary>只知道自动运行过的不写时间，免得被当成用过。</summary>
    private static string Used(InstalledApp a) => a.Usage is { OnlyRan: false, Last: { } last } ? last.ToString("yyyy-MM-dd HH:mm", System.Globalization.CultureInfo.InvariantCulture) : "";
    private static string Count(InstalledApp a) => a.Usage is { Count: > 0 } usage ? usage.Count.ToString(System.Globalization.CultureInfo.InvariantCulture) : "";

    public static string ToHtml(IReadOnlyCollection<InstalledApp> apps)
    {
        static string E(string? s) => WebUtility.HtmlEncode(s ?? "");
        var sb = new StringBuilder();
        sb.Append($$"""
            <!DOCTYPE html>
            <html lang="zh-CN"><head><meta charset="utf-8"><title>已安装程序清单</title>
            <style>
            body{font:14px/1.6 "Microsoft YaHei UI","Segoe UI",sans-serif;margin:32px;color:#1f2329}
            table{border-collapse:collapse;width:100%}th,td{text-align:left;padding:6px 10px;border-bottom:1px solid #e5e6eb}
            th{background:#f5f6f7}td.n{text-align:right;white-space:nowrap}
            </style></head><body><h1>已安装程序清单</h1>
            <p>{{E(Environment.MachineName)}} · {{DateTime.Now:yyyy-MM-dd HH:mm}} · 共 {{apps.Count}} 个</p>
            <table><tr><th>名称</th><th>版本</th><th>厂商</th><th>安装日期</th><th>最近使用</th><th>打开次数</th><th>大小</th></tr>

            """);
        foreach (var a in apps)
            sb.Append($"<tr><td>{E(a.Name)}</td><td>{E(a.Version)}</td><td>{E(a.Publisher)}</td><td>{a.InstallDate:yyyy-MM-dd}</td><td>{Used(a)}</td><td class=\"n\">{Count(a)}</td><td class=\"n\">{PathUtil.FormatSize(a.SizeBytes)}</td></tr>\n");
        return sb.Append("</table></body></html>\n").ToString();
    }

    public static string ToCsv(IReadOnlyCollection<InstalledApp> apps)
    {
        static string Q(string? s)
        {
            s ??= "";
            // 防止以 = + - @ 开头的名称在 Excel 中被当成公式执行。
            if (s.Length > 0 && s[0] is '=' or '+' or '-' or '@') s = "'" + s;
            return "\"" + s.Replace("\"", "\"\"") + "\"";
        }
        var sb = new StringBuilder("名称,版本,厂商,安装日期,最近使用,打开次数,大小(字节),安装目录\r\n");
        foreach (var a in apps)
            sb.Append($"{Q(a.Name)},{Q(a.Version)},{Q(a.Publisher)},{a.InstallDate:yyyy-MM-dd},{Used(a)},{Count(a)},{a.SizeBytes},{Q(a.InstallLocation)}\r\n");
        return sb.ToString();
    }
}
