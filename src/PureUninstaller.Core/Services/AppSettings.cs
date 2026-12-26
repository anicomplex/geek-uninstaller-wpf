namespace PureUninstaller.Core.Services;

public enum ThemeChoice { System, Light, Dark }

public sealed class AppSettings
{
    public ThemeChoice Theme { get; set; } = ThemeChoice.System;
    public string LightTheme { get; set; } = ThemeCatalog.DefaultLight;
    public string DarkTheme { get; set; } = ThemeCatalog.DefaultDark;
    public bool UseMica { get; set; } = true;
    /// <summary>界面动效。Windows 关闭动画效果时始终不播放。</summary>
    public bool UseMotion { get; set; } = true;
    public bool UseRecycleBin { get; set; } = true;
    public bool CreateRestorePoint { get; set; } = true;
    /// <summary>卸载前默认完整备份软件。</summary>
    public bool FullBackup { get; set; }
    /// <summary>完整备份保留的天数，0 表示一直保留。</summary>
    public int BackupDays { get; set; } = 30;
    /// <summary>卸载单个程序前先显示选项。</summary>
    public bool AskBeforeUninstall { get; set; } = true;
    public bool SilentBatch { get; set; } = true;
    public bool AutoCleanBatch { get; set; } = true;
    /// <summary>用户信任、不再提示的检测结果。</summary>
    public HashSet<string> TrustedFindings { get; set; } = [];

    public static AppSettings Load(string file)
    {
        try
        {
            if (!File.Exists(file)) return new();
            var json = JsonText.Parse(File.ReadAllText(file));
            return new AppSettings
            {
                Theme = json.Enum(nameof(Theme), ThemeChoice.System),
                LightTheme = json.String(nameof(LightTheme), ThemeCatalog.DefaultLight),
                DarkTheme = json.String(nameof(DarkTheme), ThemeCatalog.DefaultDark),
                UseMica = json.Bool(nameof(UseMica), true),
                UseMotion = json.Bool(nameof(UseMotion), true),
                UseRecycleBin = json.Bool(nameof(UseRecycleBin), true),
                CreateRestorePoint = json.Bool(nameof(CreateRestorePoint), true),
                FullBackup = json.Bool(nameof(FullBackup), false),
                BackupDays = int.TryParse(json.String(nameof(BackupDays), "30"), out var days) && days is >= 0 and <= 3650 ? days : 30,
                AskBeforeUninstall = json.Bool(nameof(AskBeforeUninstall), true),
                SilentBatch = json.Bool(nameof(SilentBatch), true),
                AutoCleanBatch = json.Bool(nameof(AutoCleanBatch), true),
                TrustedFindings = [.. json.Strings(nameof(TrustedFindings))],
            };
        }
        catch (Exception e) when (e is FormatException or IOException or UnauthorizedAccessException)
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
            File.WriteAllText(file, JsonText.Write(new (string, object?)[]
            {
                (nameof(Theme), Theme.ToString()),
                (nameof(LightTheme), LightTheme),
                (nameof(DarkTheme), DarkTheme),
                (nameof(UseMica), UseMica),
                (nameof(UseMotion), UseMotion),
                (nameof(UseRecycleBin), UseRecycleBin),
                (nameof(CreateRestorePoint), CreateRestorePoint),
                (nameof(FullBackup), FullBackup),
                (nameof(BackupDays), BackupDays.ToString()),
                (nameof(AskBeforeUninstall), AskBeforeUninstall),
                (nameof(SilentBatch), SilentBatch),
                (nameof(AutoCleanBatch), AutoCleanBatch),
                (nameof(TrustedFindings), TrustedFindings),
            }));
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { Log.Warn($"设置保存失败：{e.Message}"); }
    }
}
