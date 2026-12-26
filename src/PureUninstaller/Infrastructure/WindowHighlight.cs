using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;
using PureUninstaller.Core.Native;

namespace PureUninstaller.Infrastructure;

/// <summary>在目标窗口四周画出边框。由四个细长的窗口组成，不遮挡目标，也不会被准星选中。</summary>
public sealed class WindowHighlight
{
    private const int Thickness = 4;
    private readonly HwndSource[] _edges = Enumerable.Range(0, 4).Select(_ => Create()).ToArray();
    private IntPtr _shown;

    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool SetWindowPos(IntPtr window, IntPtr after, int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ShowWindow(IntPtr window, int command);

    private static HwndSource Create() => new(new HwndSourceParameters("PureUninstaller.Highlight")
    {
        WindowStyle = unchecked((int)0x80000000), /* WS_POPUP */
        ExtendedWindowStyle = 0x08000000 | 0x80 | 0x20 | 0x8, /* NOACTIVATE | TOOLWINDOW | TRANSPARENT | TOPMOST */
        Width = 1, Height = 1,
    })
    { CompositionTarget = { BackgroundColor = ((SolidColorBrush)Application.Current.Resources["Accent"]).Color } };

    public void Show(IntPtr window)
    {
        if (window == _shown) return;
        _shown = window;
        // 全部使用物理像素，避免多显示器缩放不同时错位。
        var r = NativeMethods.GetVisibleBounds(window);
        int width = r.Right - r.Left, height = r.Bottom - r.Top;
        (int X, int Y, int W, int H)[] edges =
        [
            (r.Left, r.Top, width, Thickness), (r.Left, r.Bottom - Thickness, width, Thickness),
            (r.Left, r.Top, Thickness, height), (r.Right - Thickness, r.Top, Thickness, height),
        ];
        for (var i = 0; i < 4; i++) SetWindowPos(_edges[i].Handle, new IntPtr(-1), edges[i].X, edges[i].Y, edges[i].W, edges[i].H, 0x10 | 0x40 /* NOACTIVATE | SHOWWINDOW */);
    }

    public void Hide()
    {
        _shown = IntPtr.Zero;
        foreach (var edge in _edges) ShowWindow(edge.Handle, 0);
    }

    public void Close()
    {
        foreach (var edge in _edges) edge.Dispose();
    }
}
