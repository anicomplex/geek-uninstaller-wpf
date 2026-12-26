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

    public static void SaveSettings() => Settings.Save(AppPaths.SettingsFile);

    protected override void OnStartup(StartupEventArgs e)
    {
        base.OnStartup(e);
        DispatcherUnhandledException += OnUnhandled;
        Settings = AppSettings.Load(AppPaths.SettingsFile);
        ThemeManager.Apply(Settings.Theme);

        _instance = new Mutex(true, @"Local\PureUninstaller.SingleInstance", out var first);
        if (!first)
        {
            MessageWindow.Show(null, "净卸已经在运行", "同时开两个窗口卸载程序会互相干扰，请切换到已打开的窗口。");
            Shutdown();
            return;
        }
        MainWindow = new MainWindow();
        MainWindow.Show();
    }

    private static void OnUnhandled(object sender, DispatcherUnhandledExceptionEventArgs e)
    {
        Log.Error("未处理的异常", e.Exception);
        e.Handled = true;
        MessageWindow.Show(null, "操作没有完成", $"{e.Exception.Message}\n\n详细信息已写入日志：{AppPaths.LogFolder}");
    }
}
