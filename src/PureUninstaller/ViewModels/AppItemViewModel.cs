using System.Windows.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.ViewModels;

public sealed partial class AppItemViewModel(InstalledApp app) : ObservableObject
{
    public InstalledApp App { get; } = app;

    [ObservableProperty] private bool _isChecked;
    [ObservableProperty] private ImageSource? _icon;

    public string Name => App.Name;
    public string Version => App.Version;
    public string Publisher => App.Publisher;
    public DateTime? InstallDate => App.InstallDate;
    public string DateText => App.InstallDate?.ToString("yyyy-MM-dd") ?? "";
    public long SizeBytes => App.SizeBytes;
    public string SizeText => PathUtil.FormatSize(App.SizeBytes);
    public string Initial => App.Name.Length > 0 ? App.Name[..1].ToUpperInvariant() : "?";

    public void UpdateSize(long bytes)
    {
        App.SizeBytes = bytes;
        OnPropertyChanged(nameof(SizeBytes));
        OnPropertyChanged(nameof(SizeText));
    }
}
