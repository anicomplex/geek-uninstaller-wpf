using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows.Data;
using PureUninstaller.Infrastructure;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.ViewModels;

public sealed class RogueItemViewModel(RogueFinding finding) : ObservableObject
{
    public RogueFinding Finding { get; } = finding;

    public bool IsChecked { get; set => Set(ref field, value); } = finding.CheckedByDefault;

    public string Title => Finding.Title;
    public string Category => Finding.Rule.Category;
    public string Reason => Finding.Rule.Reason;
    public bool IsOptional => Finding.Rule.Level == RogueLevel.Optional || Finding.IsWeak;
    public string Basis => string.Join("。", new[] { Finding.IsWeak ? "只有文件名相符，可能是重名的其他软件，请核对路径" : "", Finding.Rule.Evidence.Length > 0 ? "依据：" + Finding.Rule.Evidence : "" }.Where(s => s.Length > 0));
    public string Source => Finding.Rule.Source;
    public string Group => IsOptional ? "由你决定（默认不勾选）" : "建议清理";

    public string Evidence
    {
        get
        {
            var parts = new List<string>();
            if (Finding.App is { } app)
            {
                parts.Add("已安装" + (app.Version.Length > 0 ? $" {app.Version}" : ""));
                if (PathUtil.FormatSize(app.SizeBytes) is { Length: > 0 } size) parts.Add(size);
            }
            if (Finding.RunningProcesses.Count > 0) parts.Add($"{Finding.RunningProcesses.Count} 个进程正在运行");
            void Count(LeftoverKind[] kinds, string text)
            {
                var n = Finding.Traces.Count(t => kinds.Contains(t.Kind));
                if (n > 0) parts.Add(string.Format(text, n));
            }
            Count([LeftoverKind.Service], "{0} 个服务");
            Count([LeftoverKind.ScheduledTask], "{0} 个计划任务");
            Count([LeftoverKind.RegistryValue], "{0} 个启动项");
            Count([LeftoverKind.Folder], "{0} 个文件夹");
            Count([LeftoverKind.ShortcutArguments], "{0} 个快捷方式");
            return string.Join(" · ", parts);
        }
    }

    public string Details => string.Join("\n", Finding.RunningProcesses.Select(p => $"进程  {p}")
        .Concat(Finding.Traces.Select(t => $"{LeftoverItemViewModel.KindName(t.Kind)}  {t.Path}{(t.ValueName is null ? "" : $" → {t.ValueName}")}")));
}

public sealed class RogueViewModel : ObservableObject
{
    private CancellationTokenSource? _scan;

    public RogueViewModel()
    {
        View = CollectionViewSource.GetDefaultView(Items);
        View.GroupDescriptions.Add(new PropertyGroupDescription(nameof(RogueItemViewModel.Group)));
    }

    public ObservableCollection<RogueItemViewModel> Items { get; } = [];
    public ICollectionView View { get; }

    public bool IsScanning { get; set => Set(ref field, value); }
    public bool HasScanned { get; set => Set(ref field, value); }
    public string Progress { get; set => Set(ref field, value); } = "";
    public string Headline { get; set => Set(ref field, value); } = "还没有扫描";
    public string Warning { get; set => Set(ref field, value); } = "";
    public int CheckedCount { get; set => Set(ref field, value); }

    public IReadOnlyList<RogueFinding> CheckedFindings => Items.Where(i => i.IsChecked).Select(i => i.Finding).ToList();

    public async Task ScanAsync()
    {
        _scan?.Cancel();
        _scan = new CancellationTokenSource();
        var ct = _scan.Token;
        IsScanning = true;
        try
        {
            var (rules, error) = RogueRuleSet.LoadAll(AppPaths.UserRulesFile);
            Warning = error ?? "";
            var trusted = App.Settings.TrustedFindings.ToHashSet();
            var progress = new Progress<string>(s => Progress = s);
            var findings = await Task.Run(() => new RogueDetector(SystemLayout.Current, SafetyGuard.Current, rules)
                .Scan(RegistryAppProvider.GetApps(), trusted, progress, ct), ct);
            Items.Clear();
            foreach (var finding in findings)
            {
                var item = new RogueItemViewModel(finding);
                item.PropertyChanged += (_, e) => { if (e.PropertyName == nameof(RogueItemViewModel.IsChecked)) Update(); };
                Items.Add(item);
            }
            HasScanned = true;
        }
        catch (OperationCanceledException) { return; }
        finally { if (!ct.IsCancellationRequested) IsScanning = false; }
        Update();
    }

    public void Trust(RogueItemViewModel item)
    {
        App.Settings.TrustedFindings.Add(item.Finding.Key);
        App.SaveSettings();
        Items.Remove(item);
        Update();
    }

    private void Update()
    {
        CheckedCount = Items.Count(i => i.IsChecked);
        var rogue = Items.Count(i => !i.IsOptional);
        var optional = Items.Count - rogue;
        Headline = Items.Count == 0 ? "没有发现流氓软件"
            : rogue == 0 ? $"没有发现流氓软件，另有 {optional} 项由你决定"
            : $"发现 {rogue} 项建议清理" + (optional > 0 ? $"，另有 {optional} 项由你决定" : "");
    }
}
