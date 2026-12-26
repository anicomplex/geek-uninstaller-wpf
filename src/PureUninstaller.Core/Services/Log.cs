namespace PureUninstaller.Core.Services;

public static class AppPaths
{
    public static string DataFolder { get; } = Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData, Environment.SpecialFolderOption.DoNotVerify), "PureUninstaller");
    public static string BackupFolder => Path.Combine(DataFolder, "Backup");
    public static string LogFolder => Path.Combine(DataFolder, "Logs");
    public static string MonitorFolder => Path.Combine(DataFolder, "Monitor");
    public static string StartupStateFile => Path.Combine(DataFolder, "startup.json");
    public static string SettingsFile => Path.Combine(DataFolder, "settings.json");
    public static string UserRulesFile => Path.Combine(DataFolder, "rogue-rules.user.json");
}

public static class Log
{
    private static readonly object Gate = new();

    public static void Info(string message) => Write("INFO", message);
    public static void Warn(string message) => Write("WARN", message);
    public static void Error(string message, Exception? e = null) => Write("ERROR", e is null ? message : $"{message}\n{e}");

    private static void Write(string level, string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(AppPaths.LogFolder);
                File.AppendAllText(Path.Combine(AppPaths.LogFolder, $"{DateTime.Now:yyyyMMdd}.log"),
                    $"{DateTime.Now:HH:mm:ss} [{level}] {message}{Environment.NewLine}");
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* 日志失败不影响主流程 */ }
    }
}
