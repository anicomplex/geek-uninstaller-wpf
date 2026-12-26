using System.Diagnostics;
using System.IO;
using Microsoft.Win32;
using PureUninstaller.Core;
using PureUninstaller.Core.Models;

namespace PureUninstaller.Infrastructure;

public static class ShellActions
{
    public static void OpenFolder(string path)
    {
        if (Directory.Exists(path)) Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), Compat.JoinArguments(path)));
    }

    /// <summary>在资源管理器中选中文件；文件不在时打开所在文件夹。</summary>
    public static void ShowFile(string path)
    {
        if (!File.Exists(path)) OpenFolder(Path.GetDirectoryName(path) ?? "");
        else Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), $"/select,\"{path}\""));
    }

    /// <summary>只打开网页地址。注册表里的“官网”字段由安装包写入，可能是本地程序路径。</summary>
    public static bool OpenUrl(string? url)
    {
        if (!Uri.TryCreate(url, UriKind.Absolute, out var uri) || uri.Scheme is not ("http" or "https")) return false;
        Process.Start(new ProcessStartInfo(uri.AbsoluteUri) { UseShellExecute = true });
        return true;
    }

    public static void WebSearch(string text) => OpenUrl("https://www.bing.com/search?q=" + Uri.EscapeDataString(text));

    public static void OpenInRegedit(RegistryKeyRef key)
    {
        using (var applet = Registry.CurrentUser.CreateSubKey(@"Software\Microsoft\Windows\CurrentVersion\Applets\Regedit"))
            applet.SetValue("LastKey", key.FullPath);
        Process.Start(new ProcessStartInfo(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "regedit.exe"), Compat.JoinArguments("/m")) { UseShellExecute = true });
    }
}
