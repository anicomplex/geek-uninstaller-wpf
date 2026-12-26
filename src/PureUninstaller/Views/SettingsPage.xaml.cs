using System.IO;
using System.Windows;
using System.Windows.Controls;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        VersionText.Text = $"净卸 {typeof(App).Assembly.GetName().Version?.ToString(3)}，规则库 {RogueRuleSet.LoadBuiltIn().Version}";
        // 批量卸载对话框也会改这些设置，每次显示时重新读取。
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Refresh(); };
    }

    private void Refresh()
    {
        var s = App.Settings;
        ThemeSystem.IsChecked = s.Theme == ThemeChoice.System;
        ThemeLight.IsChecked = s.Theme == ThemeChoice.Light;
        ThemeDark.IsChecked = s.Theme == ThemeChoice.Dark;
        Recycle.IsChecked = s.UseRecycleBin;
        Restore.IsChecked = s.CreateRestorePoint;
        Silent.IsChecked = s.SilentBatch;
        AutoClean.IsChecked = s.AutoCleanBatch;
        ClearTrust.IsEnabled = s.TrustedFindings.Count > 0;
    }

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        App.Settings.Theme = (ThemeChoice)Enum.Parse(typeof(ThemeChoice), (string)((RadioButton)sender).Tag);
        App.SaveSettings();
        ThemeManager.Apply(App.Settings.Theme);
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        App.Settings.UseRecycleBin = Recycle.IsChecked == true;
        App.Settings.CreateRestorePoint = Restore.IsChecked == true;
        App.Settings.SilentBatch = Silent.IsChecked == true;
        App.Settings.AutoCleanBatch = AutoClean.IsChecked == true;
        App.SaveSettings();
    }

    private void OnBackup(object sender, RoutedEventArgs e) => Open(AppPaths.BackupFolder);
    private void OnLogs(object sender, RoutedEventArgs e) => Open(AppPaths.LogFolder);

    private static void Open(string folder)
    {
        Directory.CreateDirectory(folder);
        ShellActions.OpenFolder(folder);
    }

    private void OnClearTrust(object sender, RoutedEventArgs e)
    {
        App.Settings.TrustedFindings.Clear();
        App.SaveSettings();
        Refresh();
    }
}
