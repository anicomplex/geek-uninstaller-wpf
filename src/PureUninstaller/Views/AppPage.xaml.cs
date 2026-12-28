using System.Globalization;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;
using Microsoft.Win32;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class AppPage : UserControl
{
    public static readonly IValueConverter Positive = new PositiveConverter();

    private sealed class PositiveConverter : IValueConverter
    {
        public object Convert(object value, Type targetType, object parameter, CultureInfo culture) => value is > 0;
        public object ConvertBack(object value, Type targetType, object parameter, CultureInfo culture) => throw new NotSupportedException();
    }

    /// <summary>全部列，包括因为窗口太窄而暂时隐藏的。</summary>
    private readonly List<GridViewColumn> _columns;

    public AppPage()
    {
        InitializeComponent();
        _columns = ((GridView)List.View).Columns.ToList();
        PreviewKeyDown += (_, e) =>
        {
            if (e.Key == Key.F5) { OnRefresh(this, e); e.Handled = true; }
            else if (e.Key == Key.F && Keyboard.Modifiers == ModifierKeys.Control) { SearchBox.Focus(); SearchBox.SelectAll(); e.Handled = true; }
        };
    }

    private AppListViewModel Vm => (AppListViewModel)DataContext;
    private InstalledApp? Current => (List.SelectedItem as AppItemViewModel)?.App;

    public async void EnsureLoaded()
    {
        if (!Vm.Loaded && !Vm.IsLoading) await Vm.LoadAsync();
    }

    private void OnClearSearch(object sender, RoutedEventArgs e)
    {
        SearchBox.Clear();
        SearchBox.Focus();
    }

    private void OnSearchKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Escape || SearchBox.Text.Length == 0) return;
        SearchBox.Clear();
        e.Handled = true;
    }

    // ---- 列表交互 ----

    private void OnHeaderClick(object sender, RoutedEventArgs e)
    {
        if (e.OriginalSource is not GridViewColumnHeader { Tag: string property }) return;
        Vm.SortBy(property);
        foreach (var column in _columns)
        {
            if (column.Header is not GridViewColumnHeader { Tag: string tag } header) continue;
            var text = ((string)header.Content).TrimEnd(' ', '↑', '↓');
            header.Content = tag == Vm.SortProperty ? $"{text} {(Vm.SortDescending ? "↓" : "↑")}" : text;
        }
    }

    /// <summary>名称列占满剩余宽度。剩余宽度不够时，先隐藏厂商，再隐藏版本。</summary>
    private void OnListSizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        const double enough = 200;
        // 双击分隔线自动调整过的列，Width 是 NaN。
        static double WidthOf(GridViewColumn c) => double.IsNaN(c.Width) ? c.ActualWidth : c.Width;
        var room = List.ActualWidth - 16 - _columns.Where(c => c != NameColumn).Sum(WidthOf);
        var hidden = new List<GridViewColumn>();
        foreach (var column in new[] { PublisherColumn, VersionColumn })
        {
            if (room >= enough) break;
            hidden.Add(column);
            room += WidthOf(column);
        }
        var shown = ((GridView)List.View).Columns;
        for (int i = 0, at = 0; i < _columns.Count; i++)
        {
            var (column, visible) = (_columns[i], !hidden.Contains(_columns[i]));
            if (visible && !shown.Contains(column)) shown.Insert(at, column);
            else if (!visible) shown.Remove(column);
            if (visible) at++;
        }
        NameColumn.Width = Math.Max(160, room);
    }

    private void OnListKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Space:
                var items = List.SelectedItems.Cast<AppItemViewModel>().ToList();
                var value = !items.All(i => i.IsChecked);
                items.ForEach(i => i.IsChecked = value);
                e.Handled = true;
                break;
            case Key.Enter or Key.Delete when Current is not null:
                OnUninstall(sender, e);
                e.Handled = true;
                break;
        }
    }

    private void OnRowDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton == MouseButton.Left) OnUninstall(sender, e);
    }

    /// <summary>勾选格里的点击只切换勾选，不选中行，也不触发双击卸载。</summary>
    private void OnCheckCellMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || (sender as FrameworkElement)?.DataContext is not AppItemViewModel item) return;
        item.IsChecked = !item.IsChecked;
        e.Handled = true;
    }

    private void OnCheckAll(object sender, RoutedEventArgs e) => Vm.ToggleVisible(((CheckBox)sender).IsChecked == true);
    private void OnClearChecks(object sender, RoutedEventArgs e) => Vm.ClearChecks();
    private async void OnRefresh(object sender, RoutedEventArgs e) => await Vm.LoadAsync();

    private void OnMenuOpened(object sender, RoutedEventArgs e)
    {
        var app = Current;
        foreach (var item in ((ContextMenu)sender).Items.OfType<MenuItem>())
        {
            var desktop = app?.Kind == AppKind.Desktop;
            item.Visibility = item.Tag is "Desktop" or "Modify" && !desktop ? Visibility.Collapsed : Visibility.Visible;
            item.IsEnabled = app is not null && item.Tag switch
            {
                "Modify" => ModifyCommand(app) is not null,
                "Folder" => FolderOf(app) is not null,
                "Website" => app.Url?.StartsWith("http", StringComparison.OrdinalIgnoreCase) == true,
                _ => true,
            };
        }
    }

    // ---- 卸载 ----

    private async void OnUninstall(object sender, RoutedEventArgs e)
    {
        if (Current is not { } app) return;
        await UninstallFlow.UninstallAsync(Window.GetWindow(this)!, app);
    }

    private async void OnBatchUninstall(object sender, RoutedEventArgs e)
    {
        var apps = Vm.CheckedApps;
        if (apps.Count == 0) return;
        var owner = Window.GetWindow(this)!;
        if (ConfirmWindow.ForBatch(owner, apps) is not { } options) return;
        if (await UninstallFlow.RunAsync(owner, $"批量卸载 {apps.Count} 个程序", apps.Select(a => new UninstallJob { App = a }), options)) Vm.ClearChecks();
    }

    private async void OnForceRemove(object sender, RoutedEventArgs e)
    {
        if (Current is not { } app) return;
        if (MessageWindow.Confirm(Window.GetWindow(this), $"强制卸载“{app.Name}”？",
                "不运行它自带的卸载程序，直接结束相关进程，再查找它的文件、注册表项、服务和快捷方式。\n\n适合卸载程序损坏或卸不掉的情况。删除前会列出清单让你确认。", "查找要删除的内容", danger: true))
            await RunForceAsync([app]);
    }

    private Task RunForceAsync(IEnumerable<InstalledApp> apps) => UninstallFlow.ForceAsync(Window.GetWindow(this)!, apps);

    private async void OnRemoveEntry(object sender, RoutedEventArgs e)
    {
        if (Current is not { RegistryKey: { } key } app) return;
        var owner = Window.GetWindow(this)!;
        if (!MessageWindow.Confirm(owner, $"从列表移除“{app.Name}”？", "只删除它在“已安装程序”里的登记，不会删除程序文件。登记信息会先备份。", "移除条目")) return;
        var item = new LeftoverItem { Kind = LeftoverKind.RegistryKey, Path = key.ToString(), Key = key, AppName = app.Name };
        var result = await Task.Run(() => new LeftoverRemover(SystemLayout.Current, SafetyGuard.Current).Remove([item])[0]);
        if (!result.Ok) MessageWindow.Show(owner, "条目没有移除", result.Message.Length > 0 ? result.Message : "该注册表项受保护。");
        await Vm.LoadAsync();
    }

    // ---- 其他菜单 ----

    private static CommandLine? ModifyCommand(InstalledApp app)
    {
        if (CommandLine.Parse(app.ModifyPath) is { } cmd) return cmd;
        // MSI 程序的 UninstallString 常为 /I{GUID}，本身就是修改界面。
        return CommandLine.Parse(app.UninstallString) is { } u && u.FileIs("msiexec.exe") && u.Arguments.StartsWith("/I", StringComparison.OrdinalIgnoreCase) ? u : null;
    }

    private async void OnModify(object sender, RoutedEventArgs e)
    {
        if (Current is not { } app || ModifyCommand(app) is not { } command) return;
        var result = await new UninstallRunner().RunAsync(command, () => false, null, CancellationToken.None);
        if (result.Outcome == RunOutcome.FailedToStart) MessageWindow.Show(Window.GetWindow(this), "无法打开修改程序", result.Message);
        await Vm.LoadAsync();
    }

    private static string? FolderOf(InstalledApp app)
    {
        var dir = app.Kind == AppKind.Store ? app.InstallLocation : new LeftoverScanner(SystemLayout.Current, SafetyGuard.Current).GetInstallDirectory(app);
        return dir is not null && Directory.Exists(dir) ? dir : null;
    }

    private void OnOpenFolder(object sender, RoutedEventArgs e)
    {
        if (Current is { } app && FolderOf(app) is { } dir) ShellActions.OpenFolder(dir);
    }

    private void OnOpenRegistry(object sender, RoutedEventArgs e)
    {
        if (Current?.RegistryKey is { } key) ShellActions.OpenInRegedit(key);
    }

    private void OnOpenWebsite(object sender, RoutedEventArgs e) => ShellActions.OpenUrl(Current?.Url);

    private void OnSearchWeb(object sender, RoutedEventArgs e)
    {
        if (Current is { } app) ShellActions.WebSearch(app.Name);
    }

    private void OnExport(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "网页 (*.html)|*.html|表格 (*.csv)|*.csv", FileName = $"已安装程序-{DateTime.Now:yyyyMMdd}" };
        if (dialog.ShowDialog(Window.GetWindow(this)) != true) return;
        var csv = Compat.Extension(dialog.FileName).Equals(".csv", StringComparison.OrdinalIgnoreCase);
        try { File.WriteAllText(dialog.FileName, csv ? AppListExporter.ToCsv(Vm.VisibleApps) : AppListExporter.ToHtml(Vm.VisibleApps), new UTF8Encoding(true)); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(Window.GetWindow(this), "导出失败", ex.Message); }
    }
}
