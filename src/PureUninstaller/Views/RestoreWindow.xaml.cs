using System.ComponentModel;
using System.Windows;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;
using PureUninstaller.ViewModels;

namespace PureUninstaller.Views;

public partial class RestoreWindow : Window
{
    private readonly RestoreViewModel _vm;

    public RestoreWindow(RecoverySession session)
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        DataContext = _vm = new RestoreViewModel(session);
        Loaded += async (_, _) => await _vm.LoadAsync();
    }

    public bool Changed { get; private set; }

    private async void OnRestore(object sender, RoutedEventArgs e)
    {
        if (_vm.IsBusy) return;
        Changed = true;
        if (await _vm.RestoreAsync() is { Length: > 0 } failed) MessageWindow.Show(this, "有内容没有还原", failed);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_vm.IsBusy) e.Cancel = true;
    }
}
