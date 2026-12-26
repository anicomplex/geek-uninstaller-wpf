using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using PureUninstaller.Core;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class RoguePage : UserControl
{
    public RoguePage()
    {
        InitializeComponent();
        DataContext = ViewModel;
    }

    public RogueViewModel ViewModel { get; } = new();

    public async void EnsureScanned()
    {
        if (!ViewModel.HasScanned && !ViewModel.IsScanning) await ViewModel.ScanAsync();
    }

    private async void OnScan(object sender, RoutedEventArgs e) => await ViewModel.ScanAsync();

    private async void OnHunt(object sender, RoutedEventArgs e)
    {
        if (Window.GetWindow(this) is MainWindow main) await PopupWindow.RunAsync(main);
    }

    private void OnTrust(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RogueItemViewModel item) ViewModel.Trust(item);
    }

    private void OnSource(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is RogueItemViewModel item) ShellActions.OpenUrl(item.Source);
    }

    private async void OnClean(object sender, RoutedEventArgs e)
    {
        var findings = ViewModel.CheckedFindings;
        if (findings.Count == 0) return;
        var owner = Window.GetWindow(this)!;
        if (ConfirmWindow.ForRogue(owner, findings) is not { } options) return;
        await UninstallFlow.RunAsync(owner, "清理流氓软件", findings.Select(f => new UninstallJob { App = f.App, Finding = f }), options);
    }

    private void OnEditRules(object sender, RoutedEventArgs e)
    {
        var file = AppPaths.UserRulesFile;
        if (!File.Exists(file))
        {
            Directory.CreateDirectory(Path.GetDirectoryName(file)!);
            File.WriteAllText(file, RogueRuleSet.UserTemplate);
        }
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "notepad.exe"), Compat.JoinArguments(file)));
    }
}
