using System.IO.Compression;
using System.Runtime.CompilerServices;
using System.Xml;
using System.Xml.Linq;
using Windows.Foundation;
using Windows.Management.Deployment;

namespace PureUninstaller.Core.Services;

/// <summary>桌面软件附带注册的小应用包，Windows 11 新式右键菜单要靠它。程序文件仍在软件自己的目录里。</summary>
public sealed record ExternalPackage(string Name, string FullName, string Folder);

public static class ExternalPackages
{
    /// <summary>接口调用放在单独的方法里：系统缺少它时，异常发生在进入该方法的一刻，这里能接住。</summary>
    public static List<ExternalPackage> List()
    {
        try { return Read(); }
        catch (Exception e)
        {
            Log.Warn($"读取应用包失败：{e.Message}");
            return [];
        }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static List<ExternalPackage> Read()
    {
        var list = new List<ExternalPackage>();
        foreach (var package in new PackageManager().FindPackagesForUser(string.Empty))
        {
            try
            {
                if (package.EffectiveExternalPath is { Length: > 0 } path && PathUtil.Normalize(path) is { } folder) list.Add(new(package.Id.Name, package.Id.FullName, folder));
            }
            catch (Exception) { /* 个别损坏的包读不出位置 */ }
        }
        return list;
    }

    /// <summary>在文件夹里找出这个包的安装文件。</summary>
    public static string? FindFile(string folder, string name)
    {
        foreach (var file in FileTree.Walk(folder, maxDepth: 4).OfType<FileInfo>().Where(f => f.Extension.ToLowerInvariant() is ".msix" or ".appx"))
        {
            try
            {
                using var zip = ZipFile.OpenRead(file.FullName);
                if (zip.GetEntry("AppxManifest.xml") is not { } entry) continue;
                using var reader = XmlReader.Create(entry.Open(), new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit });
                if (XDocument.Load(reader).Root?.Elements().FirstOrDefault(e => e.Name.LocalName == "Identity")?.Attribute("Name")?.Value == name) return file.FullName;
            }
            catch (Exception e) when (e is IOException or InvalidDataException or XmlException or UnauthorizedAccessException) { }
        }
        return null;
    }

    /// <returns>出错原因，成功时为空。</returns>
    public static string Register(ExternalPackage package)
    {
        if (List().Any(p => p.Name == package.Name)) return "";
        if (FindFile(package.Folder, package.Name) is not { } file) return "找不到安装文件";
        try { return Add(file, package.Folder); }
        catch (Exception e) { return e.Message; }
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static string Add(string file, string folder)
    {
        var operation = new PackageManager().AddPackageByUriAsync(new Uri(file), new AddPackageOptions { ExternalLocationUri = new Uri(folder) });
        using var done = new ManualResetEventSlim();
        operation.Completed = (_, _) => done.Set();
        if (!done.Wait(TimeSpan.FromMinutes(1))) return "等待超时";
        if (operation.Status == AsyncStatus.Completed) return "";
        var result = operation.GetResults();
        return result.ErrorText is { Length: > 0 } text ? text : result.ExtendedErrorCode?.Message ?? "未知错误";
    }
}
