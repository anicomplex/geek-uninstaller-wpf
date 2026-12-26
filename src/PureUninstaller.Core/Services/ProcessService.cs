using System.Diagnostics;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public sealed record RunningProcess(int Id, string Name, string Path);

public static class ProcessService
{
    public static List<RunningProcess> GetProcesses()
    {
        var list = new List<RunningProcess>();
        foreach (var process in Process.GetProcesses())
        {
            using (process)
            {
                if (process.Id is 0 or 4 || process.Id == Compat.ProcessId) continue;
                if (NativeMethods.GetProcessPath(process.Id) is { } path)
                    list.Add(new RunningProcess(process.Id, Compat.FileName(path), path));
            }
        }
        return list;
    }

    /// <summary>结束指定的一个进程。进程号可能已被别的程序重用，所以同时核对路径。</summary>
    public static bool Kill(int id, string path)
    {
        try
        {
            if (NativeMethods.GetProcessPath(id) is not { } current) return true;
            if (!PathUtil.Same(current, path)) return false;
            using var process = Process.GetProcessById(id);
            process.Kill();
            return process.WaitForExit(3000);
        }
        catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return true; }
        catch (System.ComponentModel.Win32Exception) { return false; }
    }

    /// <summary>结束安装目录下的进程。Windows 目录里的进程永远不会被结束。</summary>
    public static int KillWhere(Func<RunningProcess, bool> predicate, Action<string>? log = null)
    {
        var count = 0;
        foreach (var p in GetProcesses())
        {
            if (PathUtil.IsInside(p.Path, SystemLayout.Current.Windows) || !predicate(p)) continue;
            try
            {
                using var process = Process.GetProcessById(p.Id);
                process.Kill();
                process.WaitForExit(3000);
                log?.Invoke($"已结束进程 {p.Name}（PID {p.Id}）");
                count++;
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException or System.ComponentModel.Win32Exception)
            {
                log?.Invoke($"无法结束进程 {p.Name}：{e.Message}");
            }
        }
        return count;
    }
}
