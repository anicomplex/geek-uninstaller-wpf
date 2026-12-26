using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Microsoft.Win32;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class ReportPage : UserControl
{
    public ReportPage() => InitializeComponent();

    private Window Owner => Window.GetWindow(this)!;

    private async void OnBuild(object sender, RoutedEventArgs e)
    {
        var dpi = VisualTreeHelper.GetDpi(this);
        var options = new ReportOptions
        {
            Description = Description.Text,
            IncludeApps = IncludeApps.IsChecked == true,
            AppVersion = App.Version,
            Settings = App.Settings,
            Display =
            [
                ("主屏幕", $"{SystemParameters.PrimaryScreenWidth * dpi.DpiScaleX:0}×{SystemParameters.PrimaryScreenHeight * dpi.DpiScaleY:0}，缩放 {dpi.DpiScaleX:P0}"),
                ("图形渲染级别", $"{RenderCapability.Tier >> 16}（2 为完整硬件加速）"),
                ("云母背景", ThemeManager.UsesMica ? "已启用" : ThemeManager.SupportsMica ? "支持，未启用" : "系统不支持"),
            ],
        };
        BuildButton.IsEnabled = SaveButton.IsEnabled = CopyButton.IsEnabled = false;
        Preview.Clear();
        Note.Text = "";
        Status.Visibility = Visibility.Visible;
        var progress = new Progress<string>(s => Status.Text = s);
        try
        {
            Preview.Text = await Task.Run(() => new ReportBuilder(SystemLayout.Current, SafetyGuard.Current, Redactor.Current).Build(options, progress));
            Status.Visibility = Visibility.Collapsed;
            SaveButton.IsEnabled = CopyButton.IsEnabled = true;
            Note.Text = $"{PathUtil.FormatSize(Encoding.UTF8.GetByteCount(Preview.Text))}，发送前请过目一遍";
        }
        catch (Exception ex)
        {
            Log.Error("生成诊断报告失败", ex);
            Status.Text = $"报告没有生成：{ex.Message}";
        }
        finally { BuildButton.IsEnabled = true; }
    }

    private void OnSave(object sender, RoutedEventArgs e)
    {
        var dialog = new SaveFileDialog { Filter = "Markdown (*.md)|*.md", FileName = $"净卸诊断报告-{DateTime.Now:yyyyMMdd-HHmm}.md" };
        if (dialog.ShowDialog(Owner) != true) return;
        try
        {
            File.WriteAllText(dialog.FileName, Preview.Text, new UTF8Encoding(false));
            Note.Text = $"已保存到 {dialog.FileName}";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { MessageWindow.Show(Owner, "保存失败", ex.Message); }
    }

    private void OnCopy(object sender, RoutedEventArgs e)
    {
        try
        {
            Clipboard.SetDataObject(Preview.Text, true);
            Note.Text = "已复制到剪贴板";
        }
        catch (COMException) { Note.Text = "剪贴板正被其他程序占用，请再试一次"; }
    }
}
