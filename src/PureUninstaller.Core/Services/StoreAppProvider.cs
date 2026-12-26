using PureUninstaller.Core.Models;
using Windows.ApplicationModel;
using Windows.Management.Deployment;

namespace PureUninstaller.Core.Services;

/// <summary>枚举并卸载当前用户的 Microsoft Store（MSIX/AppX）应用。</summary>
public static class StoreAppProvider
{
    public static List<InstalledApp> GetApps()
    {
        var result = new List<InstalledApp>();
        foreach (var package in new PackageManager().FindPackagesForUser(string.Empty))
        {
            try
            {
                if (package.IsFramework || package.IsResourcePackage || package.IsBundle
                    || package.SignatureKind == PackageSignatureKind.System) continue;

                var id = package.Id;
                var v = id.Version;
                result.Add(new InstalledApp
                {
                    Id = id.FullName,
                    Kind = AppKind.Store,
                    Name = Try(() => package.DisplayName) is { Length: > 0 } n ? n : id.Name,
                    Publisher = Try(() => package.PublisherDisplayName) ?? "",
                    Version = $"{v.Major}.{v.Minor}.{v.Build}.{v.Revision}",
                    InstallLocation = Try(() => package.InstalledPath),
                    DisplayIcon = Try(() => package.Logo?.LocalPath),
                    InstallDate = Try(() => (DateTime?)package.InstalledDate.LocalDateTime),
                    PackageFullName = id.FullName,
                    PackageFamilyName = id.FamilyName,
                });
            }
            catch (Exception e) { Log.Warn($"读取商店应用失败：{e.Message}"); }
        }
        return result.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList();
    }

    public static async Task<(bool Ok, string Message)> RemoveAsync(string packageFullName, CancellationToken ct)
    {
        try
        {
            var result = await new PackageManager().RemovePackageAsync(packageFullName).AsTask(ct);
            return result.ExtendedErrorCode is { } error ? (false, result.ErrorText is { Length: > 0 } t ? t : error.Message) : (true, "");
        }
        catch (Exception e) when (e is not OperationCanceledException) { return (false, e.Message); }
    }

    private static T? Try<T>(Func<T> get)
    {
        try { return get(); } catch { return default; }
    }
}
