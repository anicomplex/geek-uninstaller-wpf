using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class SettingsPage : UserControl
{
    public SettingsPage()
    {
        InitializeComponent();
        VersionText.Text = $"净卸 {App.Version}，规则库 {RogueRuleSet.LoadBuiltIn().Version}";
        // 卸载对话框也会改这些设置，每次显示时重新读取。
        IsVisibleChanged += (_, e) => { if (e.NewValue is true) Refresh(); };
    }

    private void Refresh()
    {
        var s = App.Settings;
        RefreshThemes();
        MotionBox.IsEnabled = Motion.SystemAllows;
        MotionBox.IsChecked = Motion.Enabled;
        MotionNote.Text = Motion.SystemAllows ? "切换页面、开关和主题时使用过渡动画。" : "Windows 的“动画效果”已关闭，这里也不会播放。";
        Recycle.IsChecked = s.UseRecycleBin;
        Restore.IsChecked = s.CreateRestorePoint;
        Ask.IsChecked = s.AskBeforeUninstall;
        Backup.IsChecked = s.FullBackup;
        foreach (var choice in new[] { Keep7, Keep30, Keep90, KeepAlways }) choice.IsChecked = (string)choice.Tag == s.BackupDays.ToString();
        Silent.IsChecked = s.SilentBatch;
        AutoClean.IsChecked = s.AutoCleanBatch;
        ClearTrust.IsEnabled = s.TrustedFindings.Count > 0;
    }

    /// <summary>一套主题的缩略图数据。</summary>
    public sealed class Swatch(ThemePalette palette, bool selected)
    {
        public ThemePalette Palette { get; } = palette;
        public string Name => Palette.Name;
        public string Group => Palette.IsDark ? "DarkPalette" : "LightPalette";
        public bool IsSelected { get; } = selected;
        public Brush Bg { get; } = ThemeManager.Brush(palette["Bg"]);
        public Brush Surface { get; } = ThemeManager.Brush(palette["Surface"]);
        public Brush Line { get; } = ThemeManager.Brush(palette["Line"]);
        public Brush Text { get; } = ThemeManager.Brush(palette["Text"]);
        public Brush Muted { get; } = ThemeManager.Brush(palette["Thumb"]);
        public Brush Selected { get; } = ThemeManager.Brush(palette["Selected"]);
        public Brush Accent { get; } = ThemeManager.Brush(palette["Accent"]);
    }

    private void RefreshThemes()
    {
        var s = App.Settings;
        ThemeSystem.IsChecked = s.Theme == ThemeChoice.System;
        ThemeLight.IsChecked = s.Theme == ThemeChoice.Light;
        ThemeDark.IsChecked = s.Theme == ThemeChoice.Dark;
        Mica.IsEnabled = ThemeManager.SupportsMica;
        Mica.IsChecked = ThemeManager.UsesMica;
        MicaNote.Text = ThemeManager.SupportsMica ? "窗口背景透出桌面壁纸的色调，并保留所选主题的底色。" : "需要 Windows 11 22H2 或更高版本。";
        LightThemes.ItemsSource = Swatches(false, s.LightTheme);
        DarkThemes.ItemsSource = Swatches(true, s.DarkTheme);
        ThemeHint.Text = s.Theme == ThemeChoice.System
            ? $"正在跟随系统，当前是{(ThemeManager.IsDark ? "暗色" : "亮色")}。系统切换深浅时，会在选中的两套主题之间切换。" : "";
        ThemeHint.Visibility = s.Theme == ThemeChoice.System ? Visibility.Visible : Visibility.Collapsed;

        static List<Swatch> Swatches(bool dark, string id) =>
            ThemeCatalog.All.Where(t => t.IsDark == dark).Select(t => new Swatch(t, t == ThemeCatalog.Get(id, dark))).ToList();
    }

    private void OnTheme(object sender, RoutedEventArgs e)
    {
        App.Settings.Theme = (ThemeChoice)Enum.Parse(typeof(ThemeChoice), (string)((RadioButton)sender).Tag);
        ApplyTheme();
    }

    private void OnMica(object sender, RoutedEventArgs e)
    {
        App.Settings.UseMica = Mica.IsChecked == true;
        ApplyTheme();
    }

    private void OnMotion(object sender, RoutedEventArgs e)
    {
        App.Settings.UseMotion = MotionBox.IsChecked == true;
        App.SaveSettings();
    }

    private void OnPalette(object sender, RoutedEventArgs e)
    {
        if ((sender as FrameworkElement)?.DataContext is not Swatch { Palette: var palette }) return;
        if (palette.IsDark) App.Settings.DarkTheme = palette.Id;
        else App.Settings.LightTheme = palette.Id;
        // 固定深浅时，点另一组的主题就直接切过去；跟随系统时只更换那一组的选择。
        if (App.Settings.Theme != ThemeChoice.System) App.Settings.Theme = palette.IsDark ? ThemeChoice.Dark : ThemeChoice.Light;
        ApplyTheme();
    }

    private void ApplyTheme()
    {
        App.SaveSettings();
        Motion.CrossFade(Window.GetWindow(this), () =>
        {
            ThemeManager.Apply();
            RefreshThemes();
        });
    }

    private void OnChanged(object sender, RoutedEventArgs e)
    {
        App.Settings.UseRecycleBin = Recycle.IsChecked == true;
        App.Settings.CreateRestorePoint = Restore.IsChecked == true;
        App.Settings.AskBeforeUninstall = Ask.IsChecked == true;
        App.Settings.FullBackup = Backup.IsChecked == true;
        App.Settings.SilentBatch = Silent.IsChecked == true;
        App.Settings.AutoCleanBatch = AutoClean.IsChecked == true;
        App.SaveSettings();
    }

    private void OnDays(object sender, RoutedEventArgs e)
    {
        App.Settings.BackupDays = int.Parse((string)((RadioButton)sender).Tag);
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
