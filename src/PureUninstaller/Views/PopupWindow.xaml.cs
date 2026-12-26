using System.Windows;
using PureUninstaller.Core;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

/// <summary>显示一个窗口的来源，并给出对应的处理方式。</summary>
public partial class PopupWindow : Window
{
    private readonly PopupSource _source;

    private PopupWindow(PopupSource source)
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        _source = source;
        var file = Compat.FileName(source.Program);
        (Heading.Text, Advice.Text) = source switch
        {
            { Owner: PopupOwner.Windows } => ("这是 Windows 自带的窗口", "它由系统程序显示，不能卸载。"),
            { Owner: PopupOwner.Browser } => ($"这个窗口来自浏览器“{source.App?.Name ?? file}”",
                "如果是右下角的网站通知，通常不用卸载浏览器：在浏览器的“设置 → 网站权限 → 通知”里关掉不认识的网站就行。"),
            { App: { } app } => ($"这个窗口属于“{app.Name}”", "可以直接卸载它。如果还想用，也可以到“启动项”里停用它的自动启动。"),
            _ => ("这个窗口的程序不在已安装列表里", "没有登记卸载信息，常见于绿色软件和被静默装上的组件。可以用强制卸载查找并清理它。"),
        };
        TitleText.Text = source.Window.Title.Length > 0 ? source.Window.Title : "（没有标题）";
        FileText.Text = source.Program + (source.Host.Length > 0 ? $"\n由系统程序 {source.Host} 代为运行" : "");
        IdentityText.Text = string.Join(" · ", new[] { source.Identity.Description, source.Identity.Company }.Where(s => s.Length > 0)) is { Length: > 0 } text ? text : "（文件里没有写）";
        StartedText.Text = source.StartedBy.Count > 0 ? string.Join("\n", source.StartedBy.Select(e => $"{LeftoverItemViewModel.KindName(e.Kind)} {e.DisplayPath}")) : "没有找到直接启动它的启动项，可能由其他程序启动";
        ActionButton.Content = source.App is null ? "强制卸载…" : "卸载…";
        if (source.Owner == PopupOwner.Windows) ActionButton.Visibility = KillButton.Visibility = Visibility.Collapsed;
    }

    /// <summary>从选择窗口到处理的完整流程。</summary>
    public static async Task RunAsync(MainWindow main)
    {
        if (HunterWindow.Pick(main) is not { } target) return;
        var source = await Task.Run(() => WindowInspector.Analyze(target, RegistryAppProvider.GetApps(), PersistenceScanner.Scan(SystemLayout.Current), SystemLayout.Current, SafetyGuard.Current));
        Log.Info($"定位窗口：{source.Window.Title} → {source.Program}");
        if (new PopupWindow(source) { Owner = main }.ShowDialog() != true) return;
        if (source.App is { } app) await UninstallFlow.UninstallAsync(main, app);
        else main.ShowForce(source.Program);
    }

    private void OnAction(object sender, RoutedEventArgs e) => DialogResult = true;
    private void OnOpen(object sender, RoutedEventArgs e) => ShellActions.ShowFile(_source.Program);

    private async void OnKill(object sender, RoutedEventArgs e)
    {
        KillButton.IsEnabled = false;
        var id = _source.Window.ProcessId;
        var path = _source.Window.ProcessPath;
        // 由系统程序代为运行时，进程本身在 Windows 目录里，所以按进程号精确结束这一个。
        var killed = await Task.Run(() => ProcessService.Kill(id, path));
        KillButton.Content = killed ? "已结束" : "无法结束";
    }
}
