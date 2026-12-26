using System.Windows;
using System.Windows.Threading;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.Views;

namespace PureUninstaller;

public partial class App : Application
{
    private Mutex? _instance;

    public static AppSettings Settings { get; private set; } = new();

    public static string Version { get; } = typeof(App).Assembly.GetName().Version?.ToString(3) ?? "";

    public static void SaveSettings() => Settings.Save(AppPaths.SettingsFile);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        Settings = AppSettings.Load(AppPaths.SettingsFile);
        ThemeManager.Apply();
        AppDomain.CurrentDomain.UnhandledException += (_, args) => Log.Error("程序异常退出", args.ExceptionObject as Exception);
        TaskScheduler.UnobservedTaskException += (_, args) => Log.Error("后台任务出错", args.Exception);

        _instance = new Mutex(true, @"Local\PureUninstaller.SingleInstance", out var first);
        if (!first)
        {
            MessageWindow.Show(null, "净卸已经在运行", "同时开两个窗口卸载程序会互相干扰，请切换到已打开的窗口。");
            Shutdown();
            return;
        }
        Log.Info($"净卸 {Version} 启动");
        MainWindow = new MainWindow();
        MainWindow.Show();
        var days = Settings.BackupDays;
        Task.Run(() => RecoveryCenter.Default.Purge(AppBackupStore.Default, days, DateTime.Now));
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("未处理的异常", e.Exception);
        e.Handled = true;
        var report = MessageWindow.Confirm(null, "操作没有完成", $"{e.Exception.Message}\n\n详细信息已写入日志。可以生成一份诊断报告，发给别人帮忙分析。", "生成报告", cancel: "关闭");
        if (report) (Current.MainWindow as MainWindow)?.ShowReport();
    }
}
