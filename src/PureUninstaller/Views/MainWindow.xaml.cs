using System.ComponentModel;
using System.Windows;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class MainWindow : Window
{
    public MainWindow()
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        // 小屏幕或缩放比例较高时，避免窗口超出屏幕。
        Width = Math.Max(MinWidth, Math.Min(Width, SystemParameters.WorkArea.Width));
        Height = Math.Max(MinHeight, Math.Min(Height, SystemParameters.WorkArea.Height));
        DesktopPage.DataContext = new AppListViewModel(AppKind.Desktop, RegistryAppProvider.GetApps);
        StorePage.DataContext = new AppListViewModel(AppKind.Store, StoreAppProvider.GetApps);
        NavArea.SizeChanged += (_, _) => MovePill(false);
        NavDesktop.IsChecked = true;
        FileDrop.Enable(this, OnFileDropped);
    }

    public void ShowReport() => NavReport.IsChecked = true;

    /// <summary>在安装监控页拖入的是安装程序，其他页面拖入的都视为要强制卸载的程序。</summary>
    private async void OnFileDropped(string path)
    {
        // 有对话框打开时窗口处于禁用状态，此时不响应。
        if (OwnedWindows.Count > 0) return;
        if (NavMonitor.IsChecked == true)
        {
            await MonitorPageView.StartAsync(path);
            return;
        }
        ShowForce(path);
    }

    /// <summary>打开强制卸载页，并根据文件预填。</summary>
    public void ShowForce(string path)
    {
        NavForce.IsChecked = true;
        ForcePageView.Inspect(path);
    }

    public void ShowRecovery() => NavRecovery.IsChecked = true;

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (!e.Cancel && MonitorPageView.ViewModel.IsRecording
            && !MessageWindow.Confirm(this, "安装监控还没有结束", "现在退出就不会生成这次安装的记录。", "退出", cancel: "返回")) e.Cancel = true;
        if (!e.Cancel && JunkPageView.ViewModel.IsCleaning
            && !MessageWindow.Confirm(this, "正在清理垃圾", "现在退出会中断清理。", "退出", cancel: "返回")) e.Cancel = true;
    }

    private FrameworkElement? _nav;

    /// <summary>把选中底色移到当前导航项。窗口大小变化时底部的导航项会移动，要跟着走。</summary>
    private void MovePill(bool animate)
    {
        if (_nav is { ActualHeight: > 0 }) Motion.MoveY(NavPill, _nav.TranslatePoint(default, NavArea).Y, animate);
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        (FrameworkElement Page, object Nav)[] pages = [(DesktopPage, NavDesktop), (StorePage, NavStore), (RoguePageView, NavRogue), (JunkPageView, NavJunk),
            (StartupPageView, NavStartup), (ForcePageView, NavForce), (MonitorPageView, NavMonitor), (RecoveryPageView, NavRecovery),
            (ReportPageView, NavReport), (SettingsPageView, NavSettings)];
        foreach (var (page, nav) in pages) page.Visibility = nav == sender ? Visibility.Visible : Visibility.Collapsed;
        Motion.Enter(pages.First(p => p.Nav == sender).Page);
        _nav = (FrameworkElement)sender;
        MovePill(IsLoaded);
        if (sender == NavDesktop) DesktopPage.EnsureLoaded();
        else if (sender == NavStore) StorePage.EnsureLoaded();
        else if (sender == NavRogue) RoguePageView.EnsureScanned();
        else if (sender == NavJunk) JunkPageView.EnsureScanned();
    }

    /// <summary>任一页面卸载程序后，其他页面的数据也已过期。</summary>
    public async Task RefreshAfterChangeAsync()
    {
        var tasks = new List<Task>();
        if (DesktopPage.DataContext is AppListViewModel { Loaded: true } desktop) tasks.Add(desktop.LoadAsync());
        if (StorePage.DataContext is AppListViewModel { Loaded: true } store && StorePage.IsVisible) tasks.Add(store.LoadAsync());
        if (RoguePageView.ViewModel.HasScanned) tasks.Add(RoguePageView.ViewModel.ScanAsync());
        await Task.WhenAll(tasks);
    }
}
