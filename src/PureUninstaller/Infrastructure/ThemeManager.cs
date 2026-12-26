using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using Microsoft.Win32;
using PureUninstaller.Core.Services;

namespace PureUninstaller.Infrastructure;

public static class ThemeManager
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    public static bool IsDark { get; private set; }

    static ThemeManager() => SystemEvents.UserPreferenceChanged += (_, e) =>
    {
        if (e.Category == UserPreferenceCategory.General && App.Settings.Theme == ThemeChoice.System)
            Application.Current?.Dispatcher.BeginInvoke(() => Apply(ThemeChoice.System));
    };

    public static void Apply(ThemeChoice choice)
    {
        IsDark = choice switch { ThemeChoice.Dark => true, ThemeChoice.Light => false, _ => SystemUsesDark() };
        var uri = new Uri($"Themes/{(IsDark ? "Dark" : "Light")}.xaml", UriKind.Relative);
        Application.Current.Resources.MergedDictionaries[0] = new ResourceDictionary { Source = uri };
        foreach (Window window in Application.Current.Windows) ApplyTitleBar(window);
    }

    /// <summary>让系统标题栏跟随深浅色。</summary>
    public static void ApplyTitleBar(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            window.SourceInitialized += (_, _) => ApplyTitleBar(window);
            return;
        }
        var dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
    }

    private static bool SystemUsesDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }
}
