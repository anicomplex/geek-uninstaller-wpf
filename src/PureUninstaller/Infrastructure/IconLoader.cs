using System.IO;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Microsoft.Win32;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;
using PureUninstaller.Core.Services;

namespace PureUninstaller.Infrastructure;

public static class IconLoader
{
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)]
    private static extern uint ExtractIconExW(string file, int index, IntPtr[]? large, IntPtr[]? small, uint count);

    [DllImport("user32.dll")]
    private static extern bool DestroyIcon(IntPtr icon);

    /// <summary>在后台线程调用。返回的图像已冻结，可以跨线程使用。</summary>
    public static ImageSource? Load(InstalledApp app)
    {
        try
        {
            if (app.Kind == AppKind.Store) return LoadStoreLogo(app.DisplayIcon);
            foreach (var (path, index) in Candidates(app))
            {
                if (File.Exists(path) && Extract(path, index) is { } image) return image;
            }
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or NotSupportedException or COMException or ArgumentException or FileFormatException) { }
        return null;
    }

    private static IEnumerable<(string, int)> Candidates(InstalledApp app)
    {
        if (CommandLine.ParseIcon(app.DisplayIcon) is { } icon) yield return icon;
        if (MsiIcon(app) is { } msi) yield return (msi, 0);
        if (CommandLine.Parse(app.UninstallString) is { } cmd && !cmd.FileIs("msiexec.exe") && !cmd.FileIs("rundll32.exe")) yield return (cmd.FileName, 0);
    }

    private static string? MsiIcon(InstalledApp app)
    {
        if (!Guid.TryParse(app.KeyName, out var guid)) return null;
        // MSI 以“压缩 GUID”（各段字符逆序）登记产品图标。
        var s = guid.ToString("N").ToUpperInvariant();
        int[] parts = [8, 4, 4, 2, 2, 2, 2, 2, 2, 2, 2];
        var packed = "";
        var at = 0;
        foreach (var n in parts)
        {
            packed += new string(s.Substring(at, n).Reverse().ToArray());
            at += n;
        }
        using var key = Registry.ClassesRoot.OpenSubKey($@"Installer\Products\{packed}");
        return key?.GetValue("ProductIcon") as string is { Length: > 0 } p ? Environment.ExpandEnvironmentVariables(p) : null;
    }

    private static BitmapSource? Extract(string path, int index)
    {
        if (Compat.Extension(path).ToLowerInvariant() is ".png" or ".bmp" or ".jpg") return LoadBitmap(path);
        var large = new IntPtr[1];
        if (ExtractIconExW(path, index, large, null, 1) == 0 || large[0] == IntPtr.Zero)
        {
            if (index == 0 || ExtractIconExW(path, 0, large, null, 1) == 0 || large[0] == IntPtr.Zero) return null;
        }
        try
        {
            var image = Imaging.CreateBitmapSourceFromHIcon(large[0], Int32Rect.Empty, BitmapSizeOptions.FromEmptyOptions());
            image.Freeze();
            return image;
        }
        finally { DestroyIcon(large[0]); }
    }

    private static BitmapSource? LoadStoreLogo(string? logo)
    {
        if (string.IsNullOrEmpty(logo)) return null;
        if (!File.Exists(logo))
        {
            // 清单里写的是 StoreLogo.png，实际文件多为 StoreLogo.scale-100.png。
            var dir = Path.GetDirectoryName(logo);
            if (dir is null || !Directory.Exists(dir)) return null;
            logo = Directory.EnumerateFiles(dir, Compat.FileStem(logo!) + ".*" + Compat.Extension(logo!))
                .Where(f => !f.Contains("contrast", StringComparison.OrdinalIgnoreCase)).OrderBy(f => f.Length).FirstOrDefault();
        }
        return logo is null ? null : LoadBitmap(logo);
    }

    private static BitmapImage LoadBitmap(string path)
    {
        var image = new BitmapImage();
        image.BeginInit();
        image.CacheOption = BitmapCacheOption.OnLoad;
        image.DecodePixelWidth = 64;
        image.UriSource = new Uri(path);
        image.EndInit();
        image.Freeze();
        return image;
    }
}
