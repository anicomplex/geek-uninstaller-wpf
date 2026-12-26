using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace PureUninstaller.Core.Services;

[JsonConverter(typeof(JsonStringEnumConverter<ThemeChoice>))]
public enum ThemeChoice { System, Light, Dark }

public sealed class AppSettings
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public bool UseRecycleBin { get; set; } = true;
    public bool CreateRestorePoint { get; set; } = true;
    public bool SilentBatch { get; set; } = true;
    public bool AutoCleanBatch { get; set; } = true;
    /// <summary>用户信任、不再提示的检测结果。</summary>
    public HashSet<string> TrustedFindings { get; set; } = [];

    private static readonly JsonSerializerOptions Options = new() { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    public static AppSettings Load(string file)
    {
        try { return File.Exists(file) ? JsonSerializer.Deserialize<AppSettings>(File.ReadAllText(file), Options) ?? new() : new(); }
        catch (Exception e) when (e is JsonException or IOException or UnauthorizedAccessException)
        {
            Log.Warn($"设置文件无法读取，使用默认设置：{e.Message}");
            return new();
        }
    }

    public void Save(string file)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, JsonSerializer.Serialize(this, Options));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"设置保存失败：{e.Message}"); }
    }
}
