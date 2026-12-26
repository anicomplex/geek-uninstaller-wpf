using System.ComponentModel;
using System.Windows;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class ProgressWindow : Window
{
    private readonly ProgressViewModel _vm;

    public ProgressWindow(ProgressViewModel vm)
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        DataContext = _vm = vm;
        CloseButton.IsEnabled = false;
        if (vm.Jobs.Count == 1) StopButton.Visibility = Visibility.Collapsed;
        vm.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(vm.LogText)) LogScroll.ScrollToEnd(); };
        Loaded += async (_, _) =>
        {
            await vm.RunAsync();
            CloseButton.IsEnabled = true;
            StopButton.Visibility = Visibility.Collapsed;
            // 单个程序的流程与 Geek Uninstaller 一致：卸载完直接进入残留确认。
            if (vm.Jobs.Count == 1 && vm.LeftoverCount > 0 && vm.UnfinishedCount == 0) OnReview(this, new RoutedEventArgs());
        };
    }

    public bool ReviewLeftovers { get; private set; }
    public bool ForceUnfinished { get; private set; }
    public bool ShowRecovery { get; private set; }

    private void OnClosing(object? sender, CancelEventArgs e)
    {
        if (_vm.IsRunning) e.Cancel = true;
    }

    private void OnClose(object sender, RoutedEventArgs e) => Close();
    private void OnSkip(object sender, RoutedEventArgs e) => _vm.Skip();

    private void OnStop(object sender, RoutedEventArgs e)
    {
        _vm.CancelRemaining();
        StopButton.IsEnabled = false;
        StopButton.Content = "当前任务完成后停止";
    }

    private void OnReview(object sender, RoutedEventArgs e)
    {
        ReviewLeftovers = true;
        Close();
    }

    private void OnForce(object sender, RoutedEventArgs e)
    {
        ForceUnfinished = true;
        ReviewLeftovers = _vm.LeftoverCount > 0;
        Close();
    }

    private void OnToggleLog(object sender, RoutedEventArgs e)
    {
        var show = LogPanel.Visibility != Visibility.Visible;
        LogPanel.Visibility = show ? Visibility.Visible : Visibility.Collapsed;
        LogToggle.Content = show ? "隐藏日志" : "显示日志";
        LogScroll.ScrollToEnd();
        if (show) Motion.Enter(LogPanel);
    }

    private void OnOpenBackup(object sender, RoutedEventArgs e)
    {
        ShowRecovery = true;
        Close();
    }
}
