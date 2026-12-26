namespace PureUninstaller.Tests;

public class EngineTests
{
    private sealed class FakeRunner(Func<CommandLine, RunResult> run) : IUninstallRunner
    {
        public List<CommandLine> Calls { get; } = [];
        public Task<RunResult> RunAsync(CommandLine command, Func<bool> isGone, TimeSpan? timeout, CancellationToken skip)
        {
            Calls.Add(command);
            return Task.FromResult(run(command));
        }
    }

    private static void Unregister(InstalledApp app) => Microsoft.Win32.Registry.CurrentUser.DeleteSubKeyTree(app.RegistryKey!.Path, false);

    private static UninstallEngine Engine(Sandbox box, IUninstallRunner runner) =>
        new(box.Layout, box.Guard, runner, () => []) { CreateRestorePoint = _ => null, BackupRoot = Path.Combine(box.Root, "Backup") };

    private static InstalledApp Installed(Sandbox box, string suffix)
    {
        var dir = Path.Combine(box.Layout.ProgramFiles, box.Id + suffix);
        var un = box.MakeFile(Path.Combine(dir, "unins000.exe"));
        return box.MakeApp(box.Id + suffix, dir, uninstall: $"\"{un}\"");
    }

    [Fact]
    public async Task Batch_continues_after_a_failure_and_reports_each_result()
    {
        using var box = new Sandbox();
        InstalledApp a = Installed(box, "Alpha"), b = Installed(box, "Beta"), c = Installed(box, "Gamma");
        var runner = new FakeRunner(cmd =>
        {
            if (cmd.FileName.Contains("Beta")) return new RunResult(RunOutcome.Exited, 5);
            Unregister(cmd.FileName.Contains("Alpha") ? a : c);
            return new RunResult(RunOutcome.Exited);
        });
        var jobs = new[] { a, b, c }.Select(x => new UninstallJob { App = x }).ToList();
        await Engine(box, runner).RunAsync(jobs, new UninstallOptions { Silent = true, AutoClean = true, UseRecycleBin = false }, default);

        Assert.Equal([JobStatus.Succeeded, JobStatus.NeedsConfirmation, JobStatus.Succeeded], jobs.Select(j => j.Status));
        Assert.Contains("5", jobs[1].Message);
        Assert.All(runner.Calls, x => Assert.Contains("/VERYSILENT", x.Arguments));
        Assert.False(Directory.Exists(a.InstallLocation));
        Assert.True(Directory.Exists(b.InstallLocation), "卸载失败时不能擅自删除文件");
    }

    [Fact]
    public async Task Without_auto_clean_leftovers_wait_for_the_user()
    {
        using var box = new Sandbox();
        var app = Installed(box, "Solo");
        var job = new UninstallJob { App = app };
        await Engine(box, new FakeRunner(_ => { Unregister(app); return new RunResult(RunOutcome.Exited); })).RunAsync([job], new UninstallOptions(), default);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.True(Directory.Exists(app.InstallLocation));
        Assert.NotEmpty(job.Leftovers);
    }

    [Fact]
    public async Task Force_on_failure_removes_files_and_entry()
    {
        using var box = new Sandbox();
        var app = Installed(box, "Stubborn");
        var job = new UninstallJob { App = app, Finding = new RogueFinding { Rule = new RogueRule { Id = "t", Name = "t" }, App = app } };
        await Engine(box, new FakeRunner(_ => new RunResult(RunOutcome.Exited, 1602))).RunAsync([job], new UninstallOptions { AutoClean = true, ForceOnFailure = true, UseRecycleBin = false }, default);
        Assert.Equal(JobStatus.Succeeded, job.Status);
        Assert.False(Directory.Exists(app.InstallLocation));
        Assert.False(app.RegistryKey!.Exists());
    }

    [Fact]
    public async Task Cancel_stops_later_jobs()
    {
        using var box = new Sandbox();
        InstalledApp a = Installed(box, "One"), b = Installed(box, "Two");
        using var cts = new CancellationTokenSource();
        var runner = new FakeRunner(_ => { Unregister(a); cts.Cancel(); return new RunResult(RunOutcome.Exited); });
        var jobs = new[] { a, b }.Select(x => new UninstallJob { App = x }).ToList();
        await Engine(box, runner).RunAsync(jobs, new UninstallOptions(), cts.Token);
        Assert.Single(runner.Calls);
        Assert.Equal(JobStatus.Cancelled, jobs[1].Status);
        Assert.True(b.RegistryKey!.Exists());
    }

    [Fact]
    public async Task Runner_waits_for_child_processes()
    {
        // cmd 立即退出，但它启动的子进程还要跑一会儿，必须等到子进程结束。
        using var box = new Sandbox();
        var marker = Path.Combine(box.Root, "done.txt");
        var child = box.MakeFile(Path.Combine(box.Root, "child.cmd"), $"@ping -n 3 127.0.0.1 >nul\r\n@echo ok> \"{marker}\"\r\n");
        var parent = box.MakeFile(Path.Combine(box.Root, "parent.cmd"), $"@start \"\" /b cmd /c \"{child}\"\r\n@exit 0\r\n");
        var result = await new UninstallRunner().RunAsync(CommandLine.Parse($"cmd.exe /c \"{parent}\"")!, () => false, TimeSpan.FromSeconds(30), default);
        Assert.Equal(RunOutcome.Exited, result.Outcome);
        Assert.True(File.Exists(marker));
    }

    [Fact]
    public async Task Runner_reports_missing_file_and_skip()
    {
        Assert.Equal(RunOutcome.FailedToStart, (await new UninstallRunner().RunAsync(new CommandLine(@"C:\nope\x.exe", ""), () => false, null, default)).Outcome);
        using var cts = new CancellationTokenSource(500);
        var r = await new UninstallRunner().RunAsync(CommandLine.Parse("cmd.exe /c ping -n 5 127.0.0.1 >nul")!, () => false, null, cts.Token);
        Assert.Equal(RunOutcome.SkippedByUser, r.Outcome);
    }
}
