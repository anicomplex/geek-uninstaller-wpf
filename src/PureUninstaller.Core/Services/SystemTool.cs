using System.Diagnostics;

namespace PureUninstaller.Core.Services;

/// <summary>运行 System32 里的命令行工具。固定使用完整路径，避免被同名文件冒充。</summary>
internal static class SystemTool
{
    /// <returns>退出码；超时返回 -1。</returns>
    public static int Run(string exe, params string[] args)
    {
        var info = new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, exe), Compat.JoinArguments(args)) { CreateNoWindow = true, UseShellExecute = false };
        using var process = Process.Start(info)!;
        return process.WaitForExit(20000) ? process.ExitCode : -1;
    }
}
