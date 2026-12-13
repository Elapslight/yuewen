using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media.Animation;
using System.Windows.Threading;

namespace Yuewei.Controls;

/// <summary>
/// 阅微 · 模块分栏
///
/// 一个自带分隔条的双栏容器，供「信息流」「每日简报」「工作台」以及
/// 「信息详情（AI 结果 / 正文）」复用：
/// · <see cref="Orientation"/> 默认 Horizontal（左右两栏）；Vertical 时为上下两栏，
///   此时「左栏」是上半部分，「右栏」是下半部分；
/// · <see cref="Ratio"/> 表示第一栏占比，默认双向绑定，拖动结束即写回设置；
/// · 双击 / Home 还原 <see cref="DefaultRatio"/>，←/→（上下模式为 ↑/↓）微调 2%；
/// · <see cref="LeftVisible"/> / <see cref="RightVisible"/> 控制某一栏是否出现；
/// · <see cref="LeftMaximized"/> / <see cref="RightMaximized"/> 让某一侧占满整个分栏。
///
/// 尺寸始终以星号比例维护，所以窗口缩放时比例保持不变；只有拖动过程中
/// 是像素宽度，松手后再换算回比例。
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

    // ---------------- orientation ----------------

    /// <summary>Horizontal = the two panes sit side by side (default); Vertical = stacked.</summary>
    public System.Windows.Controls.Orientation Orientation
    {
        get => (System.Windows.Controls.Orientation)GetValue(OrientationProperty);
        set => SetValue(OrientationProperty, value);
    }

    public static readonly DependencyProperty OrientationProperty = DependencyProperty.Register(
        nameof(Orientation), typeof(System.Windows.Controls.Orientation), typeof(SplitPane),
        new PropertyMetadata(System.Windows.Controls.Orientation.Horizontal, OnLayoutChanged));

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

    /// <summary>First pane share (0.15 - 0.85). Two-way by default.</summary>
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

    public static readonly DependencyProperty LeftVisibleProperty = DependencyProperty.Register(
        nameof(LeftVisible), typeof(bool), typeof(SplitPane),
        new PropertyMetadata(true, OnLayoutChanged));

    public bool LeftVisible
    {
        get => (bool)GetValue(LeftVisibleProperty);
        set => SetValue(LeftVisibleProperty, value);
    }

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

    // ---------------- min sizes ----------------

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

    public static readonly DependencyProperty LeftMinHeightProperty = DependencyProperty.Register(
        nameof(LeftMinHeight), typeof(double), typeof(SplitPane),
        new PropertyMetadata(120.0, OnLayoutChanged));

    /// <summary>Minimum height of the first pane — only used when Orientation is Vertical.</summary>
    public double LeftMinHeight
    {
        get => (double)GetValue(LeftMinHeightProperty);
        set => SetValue(LeftMinHeightProperty, value);
    }

    public static readonly DependencyProperty RightMinHeightProperty = DependencyProperty.Register(
        nameof(RightMinHeight), typeof(double), typeof(SplitPane),
        new PropertyMetadata(140.0, OnLayoutChanged));

    /// <summary>Minimum height of the second pane — only used when Orientation is Vertical.</summary>
    public double RightMinHeight
    {
        get => (double)GetValue(RightMinHeightProperty);
        set => SetValue(RightMinHeightProperty, value);
    }

    private static void OnLayoutChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        => (d as SplitPane)?.ScheduleApply();

    // ---------------- layout ----------------

    /// <summary>First pane share of the visible split (0 when that pane is hidden).</summary>
    public double LeftFraction
    {
        get
        {
            if (Orientation == System.Windows.Controls.Orientation.Vertical)
            {
                var height = LeftRow.ActualHeight + RightRow.ActualHeight;
                return height > 1 ? LeftRow.ActualHeight / height : 0;
            }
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
        if (LeftHost == null || RightHost == null || Grip == null) return;
        _applying = true;
        try
        {
            var horizontal = Orientation == System.Windows.Controls.Orientation.Horizontal;
            var showLeft = LeftVisible && !RightMaximized;
            var showRight = RightVisible && !LeftMaximized;

            PlaceHosts(horizontal);
            if (horizontal) ApplyHorizontalSizes(showLeft, showRight);
            else ApplyVerticalSizes(showLeft, showRight);

            // The tooltip / help text must match the current axis.
            Grip.ToolTip = horizontal
                ? "拖动调整左右比例 · 双击还原 · ←/→ 微调"
                : "拖动调整上下比例 · 双击还原 · ↑/↓ 微调";
            AutomationProperties.SetHelpText(Grip, horizontal
                ? "拖动调整左右比例，双击还原，左右方向键微调"
                : "拖动调整上下比例，双击还原，上下方向键微调");
        }
        finally
        {
            _applying = false;
        }
    }

    /// <summary>Grid declares both axes; the three hosts hop between rows and columns.</summary>
    private void PlaceHosts(bool horizontal)
    {
        if (horizontal)
        {
            Place(LeftHost, 0, 0, 3, 1);
            Place(Grip, 0, 1, 3, 1);
            Place(RightHost, 0, 2, 3, 1);
            Grip.Width = 11;
            Grip.Height = double.NaN;
            Grip.ResizeDirection = GridResizeDirection.Columns;
            Grip.Cursor = Cursors.SizeWE;
        }
        else
        {
            Place(LeftHost, 0, 0, 1, 3);
            Place(Grip, 1, 0, 1, 3);
            Place(RightHost, 2, 0, 1, 3);
            Grip.Width = double.NaN;
            Grip.Height = 11;
            Grip.ResizeDirection = GridResizeDirection.Rows;
            Grip.Cursor = Cursors.SizeNS;
        }
    }

    private static void Place(UIElement element, int row, int column, int rowSpan, int columnSpan)
    {
        Grid.SetRow(element, row);
        Grid.SetRowSpan(element, rowSpan);
        Grid.SetColumn(element, column);
        Grid.SetColumnSpan(element, columnSpan);
    }

    private void ApplyHorizontalSizes(bool showLeft, bool showRight)
    {
        // Hosts span all rows, so the row heights only need to stay valid.
        LeftRow.MinHeight = RightRow.MinHeight = 0;
        LeftRow.Height = new GridLength(1, GridUnitType.Star);
        RightRow.Height = new GridLength(1, GridUnitType.Star);
        GapRow.Height = GridLength.Auto;

        LeftCol.MinWidth = showLeft ? Math.Max(0, LeftMinWidth) : 0;
        RightCol.MinWidth = showRight ? Math.Max(0, RightMinWidth) : 0;

        if (showLeft && showRight)
        {
            Grip.Visibility = Visibility.Visible;
            Grip.IsEnabled = true;
            var r = Math.Clamp(Ratio, MinRatio, MaxRatio);
            GapCol.Width = GridLength.Auto;
            LeftCol.Width = new GridLength(r, GridUnitType.Star);
            RightCol.Width = new GridLength(1 - r, GridUnitType.Star);
        }
        else
        {
            Grip.Visibility = Visibility.Collapsed;
            Grip.IsEnabled = false;
            GapCol.Width = new GridLength(0);
            LeftCol.Width = new GridLength(showLeft ? 1 : 0, GridUnitType.Star);
            RightCol.Width = new GridLength(showRight ? 1 : 0, GridUnitType.Star);
        }
    }

    private void ApplyVerticalSizes(bool showLeft, bool showRight)
    {
        // Hosts span all columns, so the column widths only need to stay valid.
        LeftCol.MinWidth = RightCol.MinWidth = 0;
        LeftCol.Width = new GridLength(1, GridUnitType.Star);
        RightCol.Width = new GridLength(0);
        GapCol.Width = new GridLength(0);

        LeftRow.MinHeight = showLeft ? Math.Max(0, LeftMinHeight) : 0;
        RightRow.MinHeight = showRight ? Math.Max(0, RightMinHeight) : 0;

        if (showLeft && showRight)
        {
            Grip.Visibility = Visibility.Visible;
            Grip.IsEnabled = true;
            var r = Math.Clamp(Ratio, MinRatio, MaxRatio);
            GapRow.Height = GridLength.Auto;
            LeftRow.Height = new GridLength(r, GridUnitType.Star);
            RightRow.Height = new GridLength(1 - r, GridUnitType.Star);
        }
        else
        {
            Grip.Visibility = Visibility.Collapsed;
            Grip.IsEnabled = false;
            GapRow.Height = new GridLength(0);
            LeftRow.Height = new GridLength(showLeft ? 1 : 0, GridUnitType.Star);
            RightRow.Height = new GridLength(showRight ? 1 : 0, GridUnitType.Star);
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
        var fraction = LeftFraction;
        if (fraction > 0.001)
        {
            var ratio = Math.Round(Math.Clamp(fraction, MinRatio, MaxRatio), 3);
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
            Key.Left or Key.Up => Math.Clamp(Ratio - 0.02, MinRatio, MaxRatio),
            Key.Right or Key.Down => Math.Clamp(Ratio + 0.02, MinRatio, MaxRatio),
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
        var fraction = LeftFraction;
        if (fraction <= 0) return;
        var percent = (int)Math.Round(fraction * 100);
        BadgeText.Text = Orientation == System.Windows.Controls.Orientation.Vertical
            ? $"上 {percent}%   ·   下 {100 - percent}%"
            : $"左 {percent}%   ·   右 {100 - percent}%";
    }

    private void HideBadge()
    {
        var fade = new DoubleAnimation(1, 0, TimeSpan.FromMilliseconds(140));
        fade.Completed += (_, _) => Badge.Visibility = Visibility.Collapsed;
        Badge.BeginAnimation(OpacityProperty, fade);
    }
}
