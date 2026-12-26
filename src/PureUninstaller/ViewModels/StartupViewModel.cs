using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.ViewModels;

public sealed class StartupItemViewModel(StartupItem item) : ObservableObject
{
    public StartupItem Item { get; } = item;

    public bool IsEnabled { get; set => Set(ref field, value); } = item.IsEnabled;
    public bool IsBusy { get; set { if (Set(ref field, value)) OnPropertyChanged(nameof(CanSwitch)); } }
    public string Error { get; set => Set(ref field, value); } = "";
    public bool CanSwitch => !IsBusy;

    public string Name => Item.Name;
    public string Group => Item.Kind switch { StartupKind.Logon => "登录启动", StartupKind.Task => "计划任务", _ => "服务" };
    public string Summary => string.Join(" · ", new[] { Item.When, Item.Company, Item.Description == Item.Name ? "" : Item.Description }.Where(s => s.Length > 0));
    public string Command => Item.Command.Length > 0 ? Item.Command : Item.Executable;
    public string ToolTip => $"{Command}\n登记位置：{Item.Location}";
    public bool IsBroken => Item.IsBroken;
    public bool CanUninstall => Item.App is not null;
    public string UninstallTip => Item.App is { } app ? $"卸载 {app.Name}" : "";
    public bool CanOpen => !Item.IsBroken && Compat.IsPathFullyQualified(Item.Executable);
}

public sealed class StartupViewModel : ObservableObject
{
    public StartupViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(StartupItemViewModel.Group)));
    }

    public ObservableCollection<StartupItemViewModel> Items { get; } = [];
    public ICollectionView View { get; }
    public string Headline { get; private set => Set(ref field, value); } = "启动项";
    public string EmptyText { get; private set => Set(ref field, value); } = "正在读取…";

    public bool IsFirstLoad { get; private set => Set(ref field, value); } = true;

    public async Task LoadAsync()
    {
        var items = await Task.Run(() => StartupManager.Default.Scan(RegistryAppProvider.GetApps()));
        Items.Clear();
        foreach (var item in items) Items.Add(new StartupItemViewModel(item));
        IsFirstLoad = false;
        EmptyText = Items.Count == 0 ? "没有第三方启动项" : "";
        Update();
    }

    public async Task SwitchAsync(StartupItemViewModel item, bool enabled)
    {
        item.IsBusy = true;
        item.Error = "";
        var error = await Task.Run(() => StartupManager.Default.SetEnabled(item.Item, enabled));
        item.IsBusy = false;
        if (error.Length > 0) item.Error = $"没有改成功：{error}";
        else item.IsEnabled = enabled;
        Update();
    }

    private void Update() => Headline = Items.Count == 0 ? "启动项" : $"{Items.Count} 个启动项，已启用 {Items.Count(i => i.IsEnabled)} 个";

    /// <returns>出错原因，成功时为空。</returns>
    public async Task<string> RemoveAsync(StartupItemViewModel item)
    {
        var result = await Task.Run(() => new LeftoverRemover(SystemLayout.Current, SafetyGuard.Current) { UseRecycleBin = App.Settings.UseRecycleBin }.Remove([item.Item.Entry])[0]);
        await LoadAsync();
        return result.Ok ? "" : result.Status == RemovalStatus.Refused ? "该项受保护。" : result.Message;
    }
}
