using System.Text;
using System.Web.Script.Serialization;

namespace PureUninstaller.Core.Services;

/// <summary>基于框架自带解析器的轻量 JSON 读写，避免为此附带额外的 DLL。</summary>
internal static class JsonText
{
    /// <summary>解析为键名不区分大小写的对象。格式错误时抛出 <see cref="FormatException"/>。</summary>
    public static JsonObject Parse(string text)
    {
        object? value;
        try { value = new JavaScriptSerializer { MaxJsonLength = int.MaxValue }.DeserializeObject(text); }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { throw new FormatException("JSON 格式错误：" + e.Message, e); }
        return value is IDictionary<string, object> map ? new JsonObject(map) : throw new FormatException("JSON 最外层必须是一个对象");
    }

    public static string Write(object? value)
    {
        var sb = new StringBuilder();
        Write(sb, value, 0);
        return sb.Append("\r\n").ToString();
    }

    private static void Write(StringBuilder sb, object? value, int depth)
    {
        var pad = new string(' ', depth * 2 + 2);
        switch (value)
        {
            case null: sb.Append("null"); break;
            case bool b: sb.Append(b ? "true" : "false"); break;
            case string s: WriteString(sb, s); break;
            case IEnumerable<(string Key, object? Value)> members:
                Block(sb, '{', '}', members.ToList(), depth, pad, m => { WriteString(sb, m.Key); sb.Append(": "); Write(sb, m.Value, depth + 1); });
                break;
            case IEnumerable<string> list:
                Block(sb, '[', ']', list.ToList(), depth, pad, s => WriteString(sb, s));
                break;
            case System.Collections.IEnumerable items:
                Block(sb, '[', ']', items.Cast<object?>().ToList(), depth, pad, i => Write(sb, i, depth + 1));
                break;
            default: throw new ArgumentException($"不支持的类型：{value.GetType()}");
        }
    }

    private static void Block<T>(StringBuilder sb, char open, char close, List<T> items, int depth, string pad, Action<T> write)
    {
        sb.Append(open);
        for (var i = 0; i < items.Count; i++)
        {
            sb.Append(i == 0 ? "\r\n" : ",\r\n").Append(pad);
            write(items[i]);
        }
        if (items.Count > 0) sb.Append("\r\n").Append(' ', depth * 2);
        sb.Append(close);
    }

    private static void WriteString(StringBuilder sb, string text)
    {
        sb.Append('"');
        foreach (var c in text)
        {
            if (c is '"' or '\\') sb.Append('\\').Append(c);
            else if (c < ' ') sb.Append("\\u").Append(((int)c).ToString("x4"));
            else sb.Append(c);
        }
        sb.Append('"');
    }
}

internal sealed class JsonObject(IDictionary<string, object> map)
{
    private readonly Dictionary<string, object> _map = Build(map);

    private static Dictionary<string, object> Build(IDictionary<string, object> source)
    {
        var result = new Dictionary<string, object>(StringComparer.OrdinalIgnoreCase);
        foreach (var pair in source) result[pair.Key] = pair.Value;
        return result;
    }

    private object? Get(string key) => _map.TryGetValue(key, out var v) ? v : null;

    private static FormatException Wrong(string key, string expected) => new($"“{key}”应为{expected}");

    public string String(string key, string? fallback = null) => Get(key) switch
    {
        string s => s,
        null => fallback ?? throw new FormatException($"缺少“{key}”"),
        _ => throw Wrong(key, "文本"),
    };

    public bool Bool(string key, bool fallback) => Get(key) switch { bool b => b, null => fallback, _ => throw Wrong(key, "true 或 false") };

    public T Enum<T>(string key, T fallback) where T : struct => Get(key) switch
    {
        null => fallback,
        string s when System.Enum.TryParse<T>(s, true, out var v) && System.Enum.IsDefined(typeof(T), v) => v,
        _ => throw Wrong(key, string.Join("、", System.Enum.GetNames(typeof(T))) + " 之一"),
    };

    public List<string> Strings(string key) => Get(key) switch
    {
        null => [],
        object[] items when items.All(i => i is string) => items.Cast<string>().ToList(),
        _ => throw Wrong(key, "文本数组"),
    };

    public List<JsonObject> Objects(string key) => Get(key) switch
    {
        null => [],
        object[] items when items.All(i => i is IDictionary<string, object>) => items.Select(i => new JsonObject((IDictionary<string, object>)i)).ToList(),
        _ => throw Wrong(key, "对象数组"),
    };
}
