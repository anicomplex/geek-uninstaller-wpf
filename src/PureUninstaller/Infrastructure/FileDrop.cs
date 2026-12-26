using System.Runtime.InteropServices;
using System.Text;
using System.Windows;
using System.Windows.Interop;

namespace PureUninstaller.Infrastructure;

/// <summary>
/// 接收从资源管理器拖入的文件。本程序以管理员身份运行，WPF 自带的拖放会被系统的权限隔离拦下，
/// 所以改用 WM_DROPFILES 并放行相关消息。
/// </summary>
public static class FileDrop
{
    private const int WM_DROPFILES = 0x233, WM_COPYDATA = 0x4A, WM_COPYGLOBALDATA = 0x49;

    [DllImport("ole32.dll")] private static extern int RevokeDragDrop(IntPtr hwnd);
    [DllImport("shell32.dll")] private static extern void DragAcceptFiles(IntPtr hwnd, [MarshalAs(UnmanagedType.Bool)] bool accept);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode)] private static extern uint DragQueryFileW(IntPtr drop, uint index, StringBuilder? file, uint size);
    [DllImport("shell32.dll")] private static extern void DragFinish(IntPtr drop);
    [DllImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static extern bool ChangeWindowMessageFilterEx(IntPtr hwnd, uint message, uint action, IntPtr info);

    public static void Enable(Window window, Action<string> onFile)
    {
        window.SourceInitialized += (_, _) =>
        {
            var handle = new WindowInteropHelper(window).Handle;
            RevokeDragDrop(handle);
            foreach (var message in new uint[] { WM_DROPFILES, WM_COPYDATA, WM_COPYGLOBALDATA }) ChangeWindowMessageFilterEx(handle, message, 1, IntPtr.Zero);
            DragAcceptFiles(handle, true);
            HwndSource.FromHwnd(handle)?.AddHook((IntPtr _, int message, IntPtr wParam, IntPtr _, ref bool handled) =>
            {
                if (message != WM_DROPFILES) return IntPtr.Zero;
                handled = true;
                string? file = null;
                try
                {
                    var length = DragQueryFileW(wParam, 0, null, 0);
                    var text = new StringBuilder((int)length + 1);
                    if (length > 0 && DragQueryFileW(wParam, 0, text, (uint)text.Capacity) > 0) file = text.ToString();
                }
                finally { DragFinish(wParam); }
                // 先让拖放结束，再处理文件，避免资源管理器跟着等待。
                if (file is not null) window.Dispatcher.BeginInvoke(() => onFile(file));
                return IntPtr.Zero;
            });
        };
    }
}
