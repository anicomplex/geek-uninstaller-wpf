using System.Windows;
using System.Windows.Input;
using PureUninstaller.Core;
using PureUninstaller.Core.Services;
using PureUninstaller.Infrastructure;

namespace PureUninstaller.Views;

/// <summary>置顶的小窗口，把准星拖到任意窗口上，找出它属于哪个程序。</summary>
public partial class HunterWindow : Window
{
    private readonly WindowHighlight _highlight = new();
    private WindowTarget? _target;
    private bool _dragging;

    private HunterWindow()
    {
        InitializeComponent();
        ThemeManager.ApplyFrame(this);
        // 放在左上方，避开弹窗最常出现的右下角。
        WindowStartupLocation = WindowStartupLocation.Manual;
        Left = SystemParameters.WorkArea.Left + 40;
        Top = SystemParameters.WorkArea.Top + 40;
        Closed += (_, _) => _highlight.Close();
        KeyDown += (_, e) => { if (e.Key == Key.Escape && !_dragging) Close(); };
    }

    /// <summary>隐藏主窗口并等待用户选择。取消时返回 null。</summary>
    public static WindowTarget? Pick(Window main)
    {
        var hunter = new HunterWindow();
        main.Hide();
        try { return hunter.ShowDialog() == true ? hunter._target : null; }
        finally
        {
            main.Show();
            main.Activate();
        }
    }

    private void OnDown(object sender, MouseButtonEventArgs e)
    {
        _dragging = Crosshair.CaptureMouse();
        _target = null;
    }

    private void OnMove(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _target = WindowInspector.AtCursor();
        if (_target is null)
        {
            _highlight.Hide();
            Info.Text = "移到要查找的窗口上";
            return;
        }
        _highlight.Show(_target.Handle);
        Info.Text = Compat.FileName(_target.ProcessPath) + (_target.Title.Length > 0 ? $"\n{_target.Title}" : "");
    }

    private void OnUp(object sender, MouseButtonEventArgs e)
    {
        if (!_dragging) return;
        OnMove(sender, e);
        _dragging = false;
        Crosshair.ReleaseMouseCapture();
        _highlight.Hide();
        if (_target is not null) DialogResult = true;
        else Info.Text = "这里没有可以识别的窗口，请再试一次。";
    }

    private void OnLost(object sender, MouseEventArgs e)
    {
        if (!_dragging) return;
        _dragging = false;
        _highlight.Hide();
    }
}
