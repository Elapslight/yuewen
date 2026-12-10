using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Yuewei.Controls;

/// <summary>
/// 阅微 · 模块分栏
///
/// 一个自带分隔条的双栏容器，供「信息流」「每日简报」「工作台」复用：
/// · <see cref="Ratio"/> 表示左栏占比，默认双向绑定，拖动结束即写回设置；
/// · 双击 / Home 还原 <see cref="DefaultRatio"/>，←/→ 微调 2%；
/// · <see cref="RightVisible"/> 控制右栏是否出现（例如信息流未选中条目时）；
/// · <see cref="LeftMaximized"/> / <see cref="RightMaximized"/> 让某一侧占满整个分栏。
///
/// 列宽始终以星号比例维护，所以窗口缩放时左右比例保持不变——这正是
/// 「按窗口比例查看内容」的要求；只有拖动过程中是像素宽度，松手后再换算回比例。
/// </summary>
public partial class SplitPane : System.Windows.Controls.UserControl
{
    private const double MinRatio = 0.15;
    private const double MaxRatio = 0.85;

    private bool _applying;
    private bool _dragging;
    private DispatcherOperation? _pendingApply;

    public SplitPane()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            ApplyLayout();
            // bindings (RightVisible / ratio) may settle one dispatcher tick after Loaded
            Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyLayout));
        };
    }

    // ---------------- content ----------------

    public static readonly DependencyProperty LeftContentProperty = DependencyProperty.Register(
        nameof(LeftContent), typeof(object), typeof(SplitPane), new PropertyMetadata(null));

    public object? LeftContent
    {
        get => GetValue(LeftContentProperty);
        set => SetValue(LeftContentProperty, value);
    }

    public static readonly DependencyProperty RightContentProperty = DependencyProperty.Register(
        nameof(RightContent), typeof(object), typeof(SplitPane), new PropertyMetadata(null));

    public object? RightContent
    {
        get => GetValue(RightContentProperty);
        set => SetValue(RightContentProperty, value);
    }

    // ---------------- ratio ----------------

    public static readonly DependencyProperty RatioProperty = DependencyProperty.Register(
        nameof(Ratio), typeof(double), typeof(SplitPane),
        new FrameworkPropertyMetadata(0.58,
            FrameworkPropertyMetadataOptions.BindsTwoWayByDefault,
            OnRatioChanged, CoerceRatio));

    private static object CoerceRatio(DependencyObject d, object baseValue)
    {
        var v = baseValue is double x && !double.IsNaN(x) ? x : 0.58;
        return Math.Clamp(v, MinRatio, MaxRatio);
    }

    private static void OnRatioChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is SplitPane pane && !pane._applying && !pane._dragging) pane.ScheduleApply();
    }

    /// <summary>Left pane share (0.15 - 0.85). Two-way by default.</summary>
    public double Ratio
    {
        get => (double)GetValue(RatioProperty);
        set => SetValue(RatioProperty, value);
    }

    public static readonly DependencyProperty DefaultRatioProperty = DependencyProperty.Register(
        nameof(DefaultRatio), typeof(double), typeof(SplitPane),
        new PropertyMetadata(0.58, OnLayoutChanged));

    /// <summary>Restored by double-click / Home.</summary>
    public double DefaultRatio
    {
        get => (double)GetValue(DefaultRatioProperty);
        set => SetValue(DefaultRatioProperty, value);
    }

    // ---------------- visibility / focus ----------------

    public static readonly DependencyProperty RightVisibleProperty = DependencyProperty.Register(
        nameof(RightVisible), typeof(bool), typeof(SplitPane),
        new PropertyMetadata(true, OnLayoutChanged));

    public bool RightVisible
    {
        get => (bool)GetValue(RightVisibleProperty);
        set => SetValue(RightVisibleProperty, value);
    }

    public static readonly DependencyProperty LeftMaximizedProperty = DependencyProperty.Register(
        nameof(LeftMaximized), typeof(bool), typeof(SplitPane),
        new PropertyMetadata(false, OnMaximizeChanged));

    public bool LeftMaximized
    {
        get => (bool)GetValue(LeftMaximizedProperty);
        set => SetValue(LeftMaximizedProperty, value);
    }

    public static readonly DependencyProperty RightMaximizedProperty = DependencyProperty.Register(
        nameof(RightMaximized), typeof(bool), typeof(SplitPane),
        new PropertyMetadata(false, OnMaximizeChanged));

    public bool RightMaximized
    {
        get => (bool)GetValue(RightMaximizedProperty);
        set => SetValue(RightMaximizedProperty, value);
    }

    private static void OnMaximizeChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is not SplitPane pane) return;
        // keep the two flags mutually exclusive
        if (pane.LeftMaximized && pane.RightMaximized)
        {
            if (e.Property == LeftMaximizedProperty) pane.SetCurrentValue(RightMaximizedProperty, false);
            else pane.SetCurrentValue(LeftMaximizedProperty, false);
        }
        pane.ScheduleApply();
    }

    // ---------------- min widths ----------------

    public static readonly DependencyProperty LeftMinWidthProperty = DependencyProperty.Register(
        nameof(LeftMinWidth), typeof(double), typeof(SplitPane),
        new PropertyMetadata(320.0, OnLayoutChanged));

    public double LeftMinWidth
    {
        get => (double)GetValue(LeftMinWidthProperty);
        set => SetValue(LeftMinWidthProperty, value);
    }

    public static readonly DependencyProperty RightMinWidthProperty = DependencyProperty.Register(
        nameof(RightMinWidth), typeof(double), typeof(SplitPane),
        new PropertyMetadata(300.0, OnLayoutChanged));

    public double RightMinWidth
    {
        get => (double)GetValue(RightMinWidthProperty);
        set => SetValue(RightMinWidthProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => (d as SplitPane)?.ScheduleApply();

    // ---------------- layout ----------------

    /// <summary>Left pane share of the visible split (0 when the left pane is hidden).</summary>
    public double LeftFraction
    {
        get
        {
            var total = LeftCol.ActualWidth + RightCol.ActualWidth;
            return total > 1 ? LeftCol.ActualWidth / total : 0;
        }
    }

    public bool IsGripVisible => Grip.Visibility == Visibility.Visible;

    /// <summary>Force a layout pass now (also used by dev smoke tests).</summary>
    public void ApplyNow() => ApplyLayout();

    private void ScheduleApply()
    {
        if (_pendingApply is { Status: DispatcherOperationStatus.Pending }) return;
        _pendingApply = Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(ApplyLayout));
    }

    private void ApplyLayout()
    {
        if (LeftCol == null || RightCol == null || Grip == null) return;
        _applying = true;
        try
        {
            var showLeft = !RightMaximized;
            var showRight = RightVisible && !LeftMaximized;

            LeftCol.MinWidth = showLeft ? Math.Max(0, LeftMinWidth) : 0;
            RightCol.MinWidth = showRight ? Math.Max(0, RightMinWidth) : 0;

            if (showLeft && showRight)
            {
                Grip.Visibility = Visibility.Visible;
                Grip.IsEnabled = true;
                var r = Math.Clamp(Ratio, MinRatio, MaxRatio);
                LeftCol.Width = new GridLength(r, GridUnitType.Star);
                RightCol.Width = new GridLength(1 - r, GridUnitType.Star);
            }
            else
            {
                Grip.Visibility = Visibility.Collapsed;
                Grip.IsEnabled = false;
                if (showLeft)
                {
                    LeftCol.Width = new GridLength(1, GridUnitType.Star);
                    RightCol.Width = new GridLength(0);
                }
                else if (showRight)
                {
                    LeftCol.Width = new GridLength(0);
                    RightCol.Width = new GridLength(1, GridUnitType.Star);
                }
                else
                {
                    LeftCol.Width = new GridLength(0);
                    RightCol.Width = new GridLength(0);
                }
            }
        }
        finally
        {
            _applying = false;
        }
    }

    // ---------------- drag / keyboard ----------------

    private void OnDragStarted(object sender, DragStartedEventArgs e)
    {
        _dragging = true;
        ShowBadge();
    }

    private void OnDragDelta(object sender, DragDeltaEventArgs e) => UpdateBadge();

    private void OnDragCompleted(object sender, DragCompletedEventArgs e)
    {
        _dragging = false;
        var total = LeftCol.ActualWidth + RightCol.ActualWidth;
        if (total > 1)
        {
            var ratio = Math.Round(Math.Clamp(LeftCol.ActualWidth / total, MinRatio, MaxRatio), 3);
            SetCurrentValue(RatioProperty, ratio);
        }
        Dispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() =>
        {
            ApplyLayout();
            HideBadge();
        }));
    }

    private void OnGripPreviewMouseDown(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount != 2) return;
        SetCurrentValue(RatioProperty, DefaultRatio);
        ApplyLayout();
        e.Handled = true;
    }

    private void OnGripKeyDown(object sender, KeyEventArgs e)
    {
        double? target = e.Key switch
        {
            Key.Left => Math.Clamp(Ratio - 0.02, MinRatio, MaxRatio),
            Key.Right => Math.Clamp(Ratio + 0.02, MinRatio, MaxRatio),
            Key.Home => DefaultRatio,
            _ => null
        };
        if (target == null) return;
        SetCurrentValue(RatioProperty, target.Value);
        ApplyLayout();
        e.Handled = true;
    }

    // ---------------- ratio badge ----------------

    private void ShowBadge()
    {
        UpdateBadge();
        Badge.Visibility = Visibility.Visible;
        Badge.BeginAnimation(OpacityProperty, new DoubleAnimation(0, 1, TimeSpan.FromMilliseconds(120)));
    }

    private void UpdateBadge()
    {
        if (!_dragging) return;
        var total = LeftCol.ActualWidth + RightCol.ActualWidth;
        if (total < 1) return;
        var percent = (int)Math.Round(LeftCol.ActualWidth / total * 100);
        BadgeText.Text = $"左 {percent}%   ·   右 {100 - percent}%";
    }

    private void HideBadge()
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => Badge.Visibility = Visibility.Collapsed;
        Badge.BeginAnimation(OpacityProperty, fade);
    }
}
