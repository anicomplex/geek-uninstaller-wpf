using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Core.Services;

public enum RunOutcome { Exited, SkippedByUser, TimedOut, FailedToStart }

public sealed record RunResult(RunOutcome Outcome, int ExitCode = 0, string Message = "");

public interface IUninstallRunner
{
    Task<RunResult> RunAsync(CommandLine command, Func<bool> isGone, TimeSpan? timeout, CancellationToken skip);
}

/// <summary>
/// 启动卸载程序并等待它“真正”结束。NSIS 和 Inno 会把自己复制到临时目录再启动一个新进程，
/// 原进程立刻退出，所以用作业对象跟踪整棵进程树。
/// </summary>
public sealed class UninstallRunner : IUninstallRunner
{
    private static readonly TimeSpan Poll = TimeSpan.FromMilliseconds(250);
    /// <summary>卸载项已消失但仍有进程（常见于弹出告别网页）时，再等这么久就继续。</summary>
    private static readonly TimeSpan LingerGrace = TimeSpan.FromSeconds(5);

    public async Task<RunResult> RunAsync(CommandLine command, Func<bool> isGone, TimeSpan? timeout, CancellationToken skip)
    {
        var job = NativeMethods.CreateJobObjectW(IntPtr.Zero, null);
        var pi = default(NativeMethods.PROCESS_INFORMATION);
        try
        {
            var si = new NativeMethods.STARTUPINFO { cb = Marshal.SizeOf<NativeMethods.STARTUPINFO>() };
            var line = new StringBuilder(command.ToString());
            if (!NativeMethods.CreateProcessW(null, line, IntPtr.Zero, IntPtr.Zero, false,
                    NativeMethods.CREATE_SUSPENDED, IntPtr.Zero, Environment.SystemDirectory, ref si, out pi))
            {
                var error = Marshal.GetLastWin32Error();
                return new RunResult(RunOutcome.FailedToStart, error, new Win32Exception(error).Message);
            }

            var tracked = job != IntPtr.Zero && NativeMethods.AssignProcessToJobObject(job, pi.hProcess);
            NativeMethods.ResumeThread(pi.hThread);

            var started = DateTime.UtcNow;
            DateTime? goneSince = null;
            while (true)
            {
                if (skip.IsCancellationRequested) return new RunResult(RunOutcome.SkippedByUser);
                var rootExited = NativeMethods.WaitForSingleObject(pi.hProcess, 0) == 0;
                if (rootExited && (!tracked || ActiveProcesses(job) == 0)) break;

                if (rootExited && isGone())
                {
                    goneSince ??= DateTime.UtcNow;
                    if (DateTime.UtcNow - goneSince > LingerGrace) break;
                }
                else goneSince = null;

                if (timeout is { } limit && DateTime.UtcNow - started > limit) return new RunResult(RunOutcome.TimedOut);
                try { await Task.Delay(Poll, skip); } catch (OperationCanceledException) { }
            }

            NativeMethods.GetExitCodeProcess(pi.hProcess, out var code);
            return new RunResult(RunOutcome.Exited, unchecked((int)code));
        }
        finally
        {
            if (pi.hThread != IntPtr.Zero) NativeMethods.CloseHandle(pi.hThread);
            if (pi.hProcess != IntPtr.Zero) NativeMethods.CloseHandle(pi.hProcess);
            // 作业未设置 KILL_ON_CLOSE，关闭句柄不会终止仍在运行的卸载程序。
            if (job != IntPtr.Zero) NativeMethods.CloseHandle(job);
        }
    }

    private static uint ActiveProcesses(IntPtr job) =>
        NativeMethods.QueryInformationJobObject(job, 1, out var info,
            Marshal.SizeOf<NativeMethods.JOBOBJECT_BASIC_ACCOUNTING_INFORMATION>(), IntPtr.Zero) ? info.ActiveProcesses : 0;
}
