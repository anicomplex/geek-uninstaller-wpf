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
        ThemeManager.ApplyTitleBar(this);
        DesktopPage.DataContext = new AppListViewModel(AppKind.Desktop, RegistryAppProvider.GetApps);
        StorePage.DataContext = new AppListViewModel(AppKind.Store, StoreAppProvider.GetApps);
        NavDesktop.IsChecked = true;
    }

    private void OnNavigate(object sender, RoutedEventArgs e)
    {
        (UIElement Page, object Nav)[] pages = [(DesktopPage, NavDesktop), (StorePage, NavStore), (RoguePageView, NavRogue), (SettingsPageView, NavSettings)];
        foreach (var (page, nav) in pages) page.Visibility = nav == sender ? Visibility.Visible : Visibility.Collapsed;
        if (sender == NavDesktop) DesktopPage.EnsureLoaded();
        else if (sender == NavStore) StorePage.EnsureLoaded();
        else if (sender == NavRogue) RoguePageView.EnsureScanned();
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
