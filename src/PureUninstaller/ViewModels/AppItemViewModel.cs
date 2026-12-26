using System.Windows.Media;
using PureUninstaller.Infrastructure;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.ViewModels;

public sealed class AppItemViewModel(InstalledApp app) : ObservableObject
{
    public InstalledApp App { get; } = app;

    public bool IsChecked { get; set => Set(ref field, value); }
    public ImageSource? Icon { get; set => Set(ref field, value); }

    public string Name => App.Name;
    public string Version => App.Version;
    public string Publisher => App.Publisher;
    public DateTime? InstallDate => App.InstallDate;
    public string DateText => App.InstallDate?.ToString("yyyy-MM-dd") ?? "";
    public long SizeBytes => App.SizeBytes;
    public string SizeText => PathUtil.FormatSize(App.SizeBytes);
    public DateTime? LastUsed => App.Usage?.Last;
    public string UsageText { get; } = app.Usage?.Text(DateTime.Now) ?? "";
    public string? UsageDetail => App.Usage?.Detail;
    public string Initial => App.Name.Length > 0 ? App.Name[..1].ToUpperInvariant() : "?";

    public void UpdateSize(long bytes)
    {
        App.SizeBytes = bytes;
        OnPropertyChanged(nameof(SizeBytes));
        OnPropertyChanged(nameof(SizeText));
    }
}
