using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Media.Imaging;
using System.Windows.Shapes;

namespace PureUninstaller.Infrastructure;

/// <summary>
/// 界面动效。模板里只写目标值，由这里决定是过渡过去还是直接到位：
/// 用户在设置里关闭，或 Windows 关闭了动画效果时，一律直接到位。
/// </summary>
public static class Motion
{
    private static readonly IEasingFunction Ease = Frozen(new CubicEase { EasingMode = EasingMode.EaseOut });
    private static readonly IEasingFunction Pop = Frozen(new BackEase { EasingMode = EasingMode.EaseOut, Amplitude = 0.4 });

    public static bool SystemAllows => SystemParameters.ClientAreaAnimation;
    public static bool Enabled => App.Settings.UseMotion && SystemAllows;

    private static IEasingFunction Frozen(EasingFunctionBase ease)
    {
        ease.Freeze();
        return ease;
    }

    private static DependencyProperty Register<T>(string name, T initial, PropertyChangedCallback changed) =>
        DependencyProperty.RegisterAttached(name, typeof(T), typeof(Motion), new PropertyMetadata(initial, changed));

    private static DoubleAnimation To(double value, int milliseconds, IEasingFunction? ease = null) =>
        new(value, TimeSpan.FromMilliseconds(milliseconds)) { EasingFunction = ease ?? Ease };

    /// <summary>设到目标值。第一次赋值和还没显示时不播放。</summary>
    private static void Go(IAnimatable target, DependencyProperty property, double value, bool animate, int milliseconds, IEasingFunction? ease = null)
    {
        if (animate) target.BeginAnimation(property, To(value, milliseconds, ease));
        else
        {
            target.BeginAnimation(property, null);
            ((DependencyObject)target).SetValue(property, value);
        }
    }

    private static bool ShouldAnimate(DependencyObject d, DependencyPropertyChangedEventArgs e) =>
        Enabled && d is FrameworkElement { IsLoaded: true, IsVisible: true } && !double.IsNaN((double)e.OldValue);

    private static T Transform<T>(UIElement element) where T : Transform, new()
    {
        if (element.RenderTransform is not T { IsFrozen: false } transform) element.RenderTransform = transform = new T();
        return transform;
    }

    // ---- 透明度，用于悬停层等 ----
    public static readonly DependencyProperty OpacityProperty = Register("Opacity", double.NaN, (d, e) =>
        Go((UIElement)d, UIElement.OpacityProperty, (double)e.NewValue, ShouldAnimate(d, e), 130));
    public static double GetOpacity(DependencyObject d) => (double)d.GetValue(OpacityProperty);
    public static void SetOpacity(DependencyObject d, double value) => d.SetValue(OpacityProperty, value);

    // ---- 水平位移，用于开关滑块 ----
    public static readonly DependencyProperty XProperty = Register("X", double.NaN, (d, e) =>
        Go(Transform<TranslateTransform>((UIElement)d), TranslateTransform.XProperty, (double)e.NewValue, ShouldAnimate(d, e), 160));
    public static double GetX(DependencyObject d) => (double)d.GetValue(XProperty);
    public static void SetX(DependencyObject d, double value) => d.SetValue(XProperty, value);

    // ---- 缩放，用于按下和勾选。只响应正在操作的控件，滚动列表时重用的行不会跟着闪 ----
    public static readonly DependencyProperty ScaleProperty = Register("Scale", double.NaN, (d, e) =>
    {
        var element = (FrameworkElement)d;
        element.RenderTransformOrigin = new Point(0.5, 0.5);
        var scale = Transform<ScaleTransform>(element);
        var value = (double)e.NewValue;
        var animate = ShouldAnimate(d, e) && element.TemplatedParent is UIElement { IsMouseOver: true } or UIElement { IsKeyboardFocused: true };
        var ease = value > (double)e.OldValue ? Pop : Ease;
        Go(scale, ScaleTransform.ScaleXProperty, value, animate, 140, ease);
        Go(scale, ScaleTransform.ScaleYProperty, value, animate, 140, ease);
    });
    public static double GetScale(DependencyObject d) => (double)d.GetValue(ScaleProperty);
    public static void SetScale(DependencyObject d, double value) => d.SetValue(ScaleProperty, value);

    // ---- 进度条 ----
    public static readonly DependencyProperty ValueProperty = Register("Value", double.NaN, (d, e) =>
        Go((RangeBase)d, RangeBase.ValueProperty, (double)e.NewValue, ShouldAnimate(d, e), 350));
    public static double GetValue(DependencyObject d) => (double)d.GetValue(ValueProperty);
    public static void SetValue(DependencyObject d, double value) => d.SetValue(ValueProperty, value);

    // ---- 持续播放：转圈和呼吸。不可见时停止，不占用资源 ----
    public static readonly DependencyProperty SpinProperty = Register("Spin", false, (d, _) => Repeat((FrameworkElement)d));
    public static bool GetSpin(DependencyObject d) => (bool)d.GetValue(SpinProperty);
    public static void SetSpin(DependencyObject d, bool value) => d.SetValue(SpinProperty, value);

    public static readonly DependencyProperty PulseProperty = Register("Pulse", false, (d, _) => Repeat((FrameworkElement)d));
    public static bool GetPulse(DependencyObject d) => (bool)d.GetValue(PulseProperty);
    public static void SetPulse(DependencyObject d, bool value) => d.SetValue(PulseProperty, value);

    private static void Repeat(FrameworkElement element)
    {
        element.IsVisibleChanged -= OnVisible;
        element.IsVisibleChanged += OnVisible;
        Update(element);

        static void OnVisible(object sender, DependencyPropertyChangedEventArgs e) => Update((FrameworkElement)sender);

        static void Update(FrameworkElement element)
        {
            var on = Enabled && element.IsVisible;
            if (GetSpin(element))
            {
                element.RenderTransformOrigin = new Point(0.5, 0.5);
                Transform<RotateTransform>(element).BeginAnimation(RotateTransform.AngleProperty, on ? Loop(0, 360, 900, false) : null);
            }
            element.BeginAnimation(UIElement.OpacityProperty, on && GetPulse(element) ? Loop(1, 0.3, 700, true) : null);
        }

        static DoubleAnimation Loop(double from, double to, int milliseconds, bool reverse)
        {
            var animation = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(milliseconds)) { AutoReverse = reverse, RepeatBehavior = RepeatBehavior.Forever };
            Timeline.SetDesiredFrameRate(animation, 30);
            return animation;
        }
    }

    // ---- 由代码触发 ----

    /// <summary>新出现的内容淡入并轻微上移。</summary>
    public static void Enter(FrameworkElement element)
    {
        if (!Enabled || !element.IsLoaded) return;
        element.BeginAnimation(UIElement.OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(160)) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop });
        Transform<TranslateTransform>(element).BeginAnimation(TranslateTransform.YProperty,
            new DoubleAnimation(10, 0, TimeSpan.FromMilliseconds(200)) { EasingFunction = Ease, FillBehavior = FillBehavior.Stop });
    }

    /// <summary>移到指定的纵向位置。</summary>
    public static void MoveY(FrameworkElement element, double y, bool animate) =>
        Go(Transform<TranslateTransform>(element), TranslateTransform.YProperty, y, animate && Enabled, 220);

    /// <summary>执行会让整个窗口变样的操作（换主题），让旧画面渐渐淡出。</summary>
    public static void CrossFade(Window? window, Action change)
    {
        if (!Enabled || window is not { IsVisible: true, Content: Grid { ActualWidth: >= 1, ActualHeight: >= 1 } root })
        {
            change();
            return;
        }
        var dpi = VisualTreeHelper.GetDpi(root);
        var image = new RenderTargetBitmap((int)Math.Ceiling(root.ActualWidth * dpi.DpiScaleX), (int)Math.Ceiling(root.ActualHeight * dpi.DpiScaleY),
            dpi.PixelsPerInchX, dpi.PixelsPerInchY, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (var context = background.RenderOpen()) context.DrawRectangle(window.Background, null, new Rect(0, 0, root.ActualWidth, root.ActualHeight));
        image.Render(background);
        image.Render(root);

        change();
        var old = new Rectangle { Fill = new ImageBrush(image), IsHitTestVisible = false };
        Grid.SetColumnSpan(old, 99);
        Grid.SetRowSpan(old, 99);
        root.Children.Add(old);
        var fade = To(0, 260);
        fade.Completed += (_, _) => root.Children.Remove(old);
        old.BeginAnimation(UIElement.OpacityProperty, fade);
    }
}
