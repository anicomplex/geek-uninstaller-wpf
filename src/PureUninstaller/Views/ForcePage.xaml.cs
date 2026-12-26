using System.IO;
using System.Windows;
using System.Windows.Controls;
using Microsoft.Win32;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

public partial class ForcePage : UserControl
{
    private const string FolderHint = "可以不填。填了以后，整个文件夹都会列入删除清单。";
    private string _publisher = "";
    private CancellationTokenSource _measure = new();

    public ForcePage()
    {
        InitializeComponent();
        FolderNote.Text = FolderHint;
    }

    private Window Owner => Window.GetWindow(this)!;

    /// <summary>根据拖入或选择的文件预填表单。</summary>
    public async void Inspect(string path)
    {
        var (target, error) = await Task.Run(() => ForcedUninstall.Inspect(path));
        ShowError(error);
        if (target is null) return;
        NameBox.Text = target.Name;
        FolderBox.Text = target.Folder;
        _publisher = target.Publisher;
    }

    private void OnPickFile(object sender, RoutedEventArgs e)
    {
        var dialog = new OpenFileDialog { Title = "选择程序或快捷方式", Filter = "程序和快捷方式 (*.exe;*.lnk)|*.exe;*.lnk|所有文件 (*.*)|*.*", DereferenceLinks = false };
        if (dialog.ShowDialog(Owner) == true) Inspect(dialog.FileName);
    }

    private void OnPickFolder(object sender, RoutedEventArgs e)
    {
        if (FolderPicker.Pick(Owner, "选择程序的安装文件夹") is { } folder) Inspect(folder);
    }

    private async void OnHunt(object sender, RoutedEventArgs e) => await PopupWindow.RunAsync((MainWindow)Owner);

    private async void OnEdited(object sender, TextChangedEventArgs e)
    {
        GoButton.IsEnabled = NameBox.Text.Trim().Length > 0 || FolderBox.Text.Trim().Length > 0;
        ShowError("");
        if (sender != FolderBox) return;

        _publisher = "";
        _measure.Cancel();
        _measure = new CancellationTokenSource();
        var ct = _measure.Token;
        FolderNote.Text = FolderHint;
        try
        {
            await Task.Delay(300, ct);
            // 受保护的目录可能非常大，也不会被删除，不必统计。
            if (PathUtil.Normalize(FolderBox.Text) is not { } folder || !SafetyGuard.Current.CanDeleteFolder(folder)) return;
            var (count, size) = await Task.Run(() =>
            {
                var n = 0;
                long bytes = 0;
                foreach (var file in FileTree.Walk(folder).OfType<FileInfo>())
                {
                    ct.ThrowIfCancellationRequested();
                    n++;
                    bytes += file.Length;
                }
                return (n, bytes);
            }, ct);
            if (count > 0) FolderNote.Text = $"整个文件夹都会列入删除清单：{count} 个文件，{PathUtil.FormatSize(size)}。";
        }
        catch (Exception ex) when (ex is OperationCanceledException or IOException) { }
    }

    private async void OnGo(object sender, RoutedEventArgs e)
    {
        var (name, folder, publisher) = (NameBox.Text, FolderBox.Text, _publisher);
        GoButton.IsEnabled = false;
        try
        {
            var (app, matched, error) = await Task.Run(() => ForcedUninstall.Resolve(name, publisher, folder, RegistryAppProvider.GetApps(), SystemLayout.Current, SafetyGuard.Current));
            ShowError(error);
            if (app is null) return;
            var body = (matched ? $"已对应到程序列表里的“{app.Name}”{(app.Version.Length > 0 ? " " + app.Version : "")}，它的卸载条目也会一并处理。\n\n" : "")
                       + "会先结束安装文件夹里正在运行的程序，再查找相关内容。删除前会列出清单让你确认。";
            if (!MessageWindow.Confirm(Owner, $"强制卸载“{app.Name}”？", body, "查找要删除的内容", danger: true)) return;
            await UninstallFlow.ForceAsync(Owner, [app]);
            // 文件夹已经删掉就清空表单，留着只会让人以为还没处理。
            if (folder.Trim().Length > 0 && !Directory.Exists(folder.Trim()))
            {
                NameBox.Clear();
                FolderBox.Clear();
            }
        }
        finally { GoButton.IsEnabled = NameBox.Text.Trim().Length > 0 || FolderBox.Text.Trim().Length > 0; }
    }

    private void ShowError(string text)
    {
        ErrorText.Text = text;
        ErrorText.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    }
}
