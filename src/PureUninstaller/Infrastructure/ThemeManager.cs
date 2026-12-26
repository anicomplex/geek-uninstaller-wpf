using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using Microsoft.Win32;
using PureUninstaller.Core.Services;

namespace PureUninstaller.Infrastructure;

public static class ThemeManager
{
    [DllImport("dwmapi.dll")]
    private static extern int DwmSetWindowAttribute(IntPtr hwnd, int attribute, ref int value, int size);

    [StructLayout(LayoutKind.Sequential)]
    private struct MARGINS { public int Left, Right, Top, Bottom; }

    [DllImport("dwmapi.dll")]
    private static extern int DwmExtendFrameIntoClientArea(IntPtr hwnd, ref MARGINS margins);

    public static bool IsDark { get; private set; }

    /// <summary>系统从 Windows 11 22H2（22621）起提供正式的云母接口。</summary>
    public static bool SupportsMica { get; } = ReadBuild() >= 22621;
    public static bool UsesMica { get; private set; }

    private static int ReadBuild()
    {
        using var key = Registry.LocalMachine.OpenSubKey(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion");
        return int.TryParse(key?.GetValue("CurrentBuild") as string, out var build) ? build : 0;
    }

    static ThemeManager() => SystemEvents.UserPreferenceChanged += (_, e) =>
    {
        if (e.Category == UserPreferenceCategory.General && App.Settings.Theme == ThemeChoice.System)
            Application.Current?.Dispatcher.BeginInvoke(Apply);
    };

    /// <summary>按当前设置应用主题。</summary>
    public static void Apply()
    {
        var settings = App.Settings;
        IsDark = settings.Theme switch { ThemeChoice.Dark => true, ThemeChoice.Light => false, _ => SystemUsesDark() };
        var palette = ThemeCatalog.Get(IsDark ? settings.DarkTheme : settings.LightTheme, IsDark);
        var dictionary = new ResourceDictionary();
        foreach (var key in ThemeCatalog.Keys) dictionary[key] = Brush(palette[key]);
        // 云母透过窗口底色显示，其余面板保持不透明。
        UsesMica = settings.UseMica && SupportsMica;
        var background = (Color)ColorConverter.ConvertFromString(palette["Bg"]);
        if (UsesMica) background.A = (byte)(255 * ThemeCatalog.MicaTint);
        dictionary["WindowBg"] = Brush(background.ToString());
        Application.Current.Resources.MergedDictionaries[0] = dictionary;
        foreach (Window window in Application.Current.Windows) ApplyFrame(window);
    }

    public static SolidColorBrush Brush(string color)
    {
        var brush = new SolidColorBrush((Color)ColorConverter.ConvertFromString(color));
        brush.Freeze();
        return brush;
    }

    /// <summary>让标题栏跟随深浅色，并按设置启用云母背景。</summary>
    public static void ApplyFrame(Window window)
    {
        var handle = new WindowInteropHelper(window).Handle;
        if (handle == IntPtr.Zero)
        {
            window.SourceInitialized += (_, _) => ApplyFrame(window);
            return;
        }
        var dark = IsDark ? 1 : 0;
        _ = DwmSetWindowAttribute(handle, 20 /* DWMWA_USE_IMMERSIVE_DARK_MODE */, ref dark, sizeof(int));
        if (!SupportsMica || HwndSource.FromHwnd(handle)?.CompositionTarget is not { } target) return;

        var backdrop = UsesMica ? 2 /* DWMSBT_MAINWINDOW，即云母 */ : 1 /* 无 */;
        var margins = UsesMica ? new MARGINS { Left = -1, Right = -1, Top = -1, Bottom = -1 } : default;
        var ok = DwmSetWindowAttribute(handle, 38 /* DWMWA_SYSTEMBACKDROP_TYPE */, ref backdrop, sizeof(int)) == 0
                 && DwmExtendFrameIntoClientArea(handle, ref margins) == 0;
        if (UsesMica && ok) target.BackgroundColor = Colors.Transparent;
        else target.BackgroundColor = ((SolidColorBrush)Application.Current.Resources["Bg"]).Color;
        // 系统拒绝时退回纯色，否则半透明的底色后面会是黑的。
        window.SetResourceReference(System.Windows.Controls.Control.BackgroundProperty, ok ? "WindowBg" : "Bg");
    }

    private static bool SystemUsesDark()
    {
        using var key = Registry.CurrentUser.OpenSubKey(@"Software\Microsoft\Windows\CurrentVersion\Themes\Personalize");
        return key?.GetValue("AppsUseLightTheme") is 0;
    }
}
