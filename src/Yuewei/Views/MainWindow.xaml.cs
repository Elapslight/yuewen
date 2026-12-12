using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yuewei.Services;
using Yuewei.ViewModels;
using Drawing = System.Drawing;
using Forms = System.Windows.Forms;

namespace Yuewei.Views;

public partial class MainWindow : Window
{
    /// <summary>WM_APP + 1: a second instance asks the running one to show its window.</summary>
    public const int ActivateMessage = 0x8001;

    private Forms.NotifyIcon? _tray;
    private Drawing.Icon? _trayIcon;
    private bool _exiting;
    private bool _trayHintShown;

    public MainViewModel Vm { get; }

    public MainWindow()
    {
        InitializeComponent();
        Vm = new MainViewModel();
        DataContext = Vm;
        SizeChanged += (_, _) => MaxBtn.Content = WindowState == WindowState.Maximized ? "\uE923" : "\uE922";
        Vm.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(MainViewModel.IsFocusMode))
                ApplyFocusMode(Vm.IsFocusMode, animate: true);
        };
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        var handle = new WindowInteropHelper(this).Handle;
        HwndSource.FromHwnd(handle)?.AddHook(WndProc);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == ActivateMessage)
        {
            ShowFromTray();
            handled = true;
        }
        return IntPtr.Zero;
    }

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ThemeService.Apply(Vm.State.Settings.Theme);
            var args = Environment.GetCommandLineArgs();
            var minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));
            var devMode = args.Any(a =>
                a.Equals("--capture", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--analyze-smoke", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--layout-smoke", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--thread-smoke", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--feature-smoke", StringComparison.OrdinalIgnoreCase));

            // The layout itself (last module, focus mode, split ratios) was restored in
            // App.OnStartup before the window was shown; here we only make the chrome match.
            ApplyFocusMode(Vm.IsFocusMode, animate: false);

            SetupTray();
            // Dev windows are driven by smoke code, not by the tray — except --feature-smoke,
            // which explicitly exercises the close-to-tray behaviour.
            _exiting = args.Any(a =>
                a.Equals("--capture", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--analyze-smoke", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--layout-smoke", StringComparison.OrdinalIgnoreCase) ||
                a.Equals("--thread-smoke", StringComparison.OrdinalIgnoreCase));

            Vm.Scheduler.Start();
            if (!devMode)
            {
                if (Vm.State.Settings.AutoAnalyzeNew) Vm.Queue.EnqueueAllPending();
                await Vm.Scheduler.CatchUpOnStartupAsync();
                // 20:00 digest catch-up: build today's digest if the evening slot passed while
                // the machine was off (data from the crawl catch-up above is used if it ran).
                await Vm.Scheduler.CatchUpDigestAsync();
            }

            if (minimized)
            {
                if (Vm.State.Settings.CloseToTray) HideToTray(notify: false);
                else WindowState = WindowState.Minimized;
            }
        }
        catch (Exception ex)
        {
            Log.Error("启动时出错：" + ex.Message);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        // Closing the window is "hide to tray" by default — the scheduler and crawler keep
        // running. The only real exits are the tray menu's 退出 item, or the user turning
        // the setting off in 设置 › 定时抓取与启动.
        if (!_exiting && Vm.State.Settings.CloseToTray)
        {
            e.Cancel = true;
            HideToTray(notify: true);
            return;
        }

        try
        {
            DisposeTray();
            Vm.State.MarkDirty("settings");
            Vm.State.SaveAllNow();
            Vm.Queue.Dispose();
            Vm.Scheduler.Stop();
        }
        catch { }
    }

    // ---------------- system tray ----------------

    private void SetupTray()
    {
        if (_tray != null) return;
        try
        {
            var resource = Application.GetResourceStream(new Uri("pack://application:,,,/Assets/app.ico"));
            _trayIcon = resource != null ? new Drawing.Icon(resource.Stream) : Drawing.SystemIcons.Application;

            var menu = new Forms.ContextMenuStrip();
            menu.Items.Add("打开主界面", null, (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray)));
            menu.Items.Add("立即抓取", null, (_, _) => Dispatcher.BeginInvoke(new Action(() =>
            {
                ShowFromTray();
                if (Vm.RunAllCommand.CanExecute(null)) Vm.RunAllCommand.Execute(null);
            })));
            menu.Items.Add(new Forms.ToolStripSeparator());
            menu.Items.Add("退出阅微", null, (_, _) => Dispatcher.BeginInvoke(new Action(ExitApplication)));

            _tray = new Forms.NotifyIcon
            {
                Icon = _trayIcon,
                Text = "阅微 · 信息聚合工作台",
                Visible = true,
                ContextMenuStrip = menu
            };
            _tray.DoubleClick += (_, _) => Dispatcher.BeginInvoke(new Action(ShowFromTray));
        }
        catch (Exception ex)
        {
            Log.Warn("托盘图标初始化失败：" + ex.Message);
        }
    }

    /// <summary>Hide the window but keep the app (and any running crawl) alive in the tray.</summary>
    private void HideToTray(bool notify)
    {
        ShowInTaskbar = false;
        Hide();
        if (!notify || _tray == null || _trayHintShown) return;
        try
        {
            _tray.ShowBalloonTip(2500, "阅微仍在后台运行",
                "双击托盘图标恢复窗口；右键图标可立即抓取或退出。", Forms.ToolTipIcon.Info);
            _trayHintShown = true;
        }
        catch { }
    }

    /// <summary>Restore from the tray (double-click, tray menu, or a second instance launch).</summary>
    public void ShowFromTray()
    {
        if (!IsVisible) Show();
        ShowInTaskbar = true;
        if (WindowState == WindowState.Minimized) WindowState = WindowState.Normal;
        Activate();
        Topmost = true;
        Topmost = false;
        Focus();
    }

    /// <summary>Real exit path (tray menu / setting off).</summary>
    public void ExitApplication()
    {
        _exiting = true;
        DisposeTray();
        Close();
    }

    public void DisposeTray()
    {
        try
        {
            if (_tray != null)
            {
                _tray.Visible = false;
                _tray.Dispose();
                _tray = null;
            }
            _trayIcon?.Dispose();
            _trayIcon = null;
        }
        catch { }
    }

    /// <summary>Tray icon currently shown — used by the --feature-smoke test.</summary>
    public bool TrayVisible => _tray is { Visible: true };

    /// <summary>Let the next Close() really exit (smoke test teardown).</summary>
    public void AllowExit() => _exiting = true;

    // ---------------- modular shell: focus mode ----------------

    /// <summary>Fold the sidebar away (or back). The sidebar collapses to width 0 with a short
    /// animation; in focus mode the header shows a compact module switcher instead of the page
    /// title, so the current module can fill the whole window without losing navigation.</summary>
    private void ApplyFocusMode(bool on, bool animate)
    {
        const double fullWidth = 236;
        if (!IsLoaded) animate = false; // restoring before the window is shown: set state directly
        Sidebar.BeginAnimation(WidthProperty, null);

        if (!animate)
        {
            Sidebar.Width = on ? 0 : fullWidth;
            Sidebar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
        }
        else
        {
            var from = Sidebar.ActualWidth;
            if (from < 1) from = on ? fullWidth : 0; // first pass, not measured yet
            var to = on ? 0.0 : fullWidth;
            Sidebar.Visibility = Visibility.Visible;
            Sidebar.Width = to;
            var slide = new DoubleAnimation(from, to, TimeSpan.FromMilliseconds(180))
            {
                EasingFunction = new QuadraticEase { EasingMode = EasingMode.EaseOut }
            };
            slide.Completed += (_, _) =>
            {
                Sidebar.BeginAnimation(WidthProperty, null);
                Sidebar.Width = to;
                Sidebar.Visibility = on ? Visibility.Collapsed : Visibility.Visible;
            };
            Sidebar.BeginAnimation(WidthProperty, slide);
        }

        FocusIcon.Text = on ? "\uE73F" : "\uE740";
        FocusLabel.Text = on ? "退出专注" : "专注";
        FocusBtn.ToolTip = on
            ? "退出专注模式（F11 或 Esc）"
            : "专注模式：收起侧栏，让当前模块占满窗口（F11，Esc 退出）";
    }

    private void OnToggleFocus(object sender, RoutedEventArgs e) => Vm.ToggleFocusMode();

    private void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.F11)
        {
            Vm.ToggleFocusMode();
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Escape && Vm.IsFocusMode && !IsTextEditing(Keyboard.FocusedElement as DependencyObject))
        {
            Vm.ExitFocusMode();
            e.Handled = true;
        }
    }

    /// <summary>Esc leaves text/combobox interaction alone (closing a popup, cancelling an edit).</summary>
    private static bool IsTextEditing(DependencyObject? d)
    {
        while (d != null)
        {
            if (d is TextBoxBase or PasswordBox or ComboBox or ComboBoxItem) return true;
            d = d is Visual visual ? VisualTreeHelper.GetParent(visual) : LogicalTreeHelper.GetParent(d);
        }
        return false;
    }

    // ---------------- header: crawl publish-date dropdown (v1.3.0) ----------------

    private void OnOpenCrawlDateMenu(object sender, RoutedEventArgs e)
    {
        if (sender is not Button button || button.ContextMenu is not { } menu) return;
        SyncCrawlDateChecks(menu);
        menu.PlacementTarget = button;
        menu.Placement = PlacementMode.Bottom;
        menu.IsOpen = true;
    }

    private void OnPickCrawlDate(object sender, RoutedEventArgs e)
    {
        if (sender is not MenuItem item || item.Tag is not string mode) return;
        if (mode == "custom")
        {
            OpenCrawlDateRangeDialog();
            return;
        }
        Vm.SetCrawlDateMode(mode);
        if (CrawlDateButton.ContextMenu is { } menu) SyncCrawlDateChecks(menu);
    }

    private void OpenCrawlDateRangeDialog()
    {
        var dialog = new CrawlDateRangeDialog(Vm.State.Settings.CrawlDateFrom, Vm.State.Settings.CrawlDateTo)
        {
            Owner = this
        };
        if (dialog.ShowDialog() == true) Vm.SetCrawlDateRange(dialog.FromDate, dialog.ToDate);
        if (CrawlDateButton.ContextMenu is { } menu) SyncCrawlDateChecks(menu);
    }

    /// <summary>Stored mode uses "all"; the custom item is checked when any range is set.</summary>
    private static void SyncCrawlDateChecks(ContextMenu menu)
    {
        var settings = AppState.Instance.Settings;
        var mode = (settings.CrawlDateMode ?? "all").Trim().ToLowerInvariant();
        var custom = mode == "custom";
        foreach (var item in menu.Items.OfType<MenuItem>())
        {
            var tag = item.Tag as string ?? "";
            item.IsChecked = tag == "custom" ? custom : tag == mode;
        }
    }

    // ---------------- window chrome ----------------

    private void OnMinimize(object sender, RoutedEventArgs e) => WindowState = WindowState.Minimized;

    private void OnMaximize(object sender, RoutedEventArgs e) =>
        WindowState = WindowState == WindowState.Maximized ? WindowState.Normal : WindowState.Maximized;

    private void OnClose(object sender, RoutedEventArgs e) => Close();

    private void OnHeaderDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ClickCount == 2)
        {
            OnMaximize(sender, new RoutedEventArgs());
            return;
        }
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    private void OnBrandDrag(object sender, MouseButtonEventArgs e)
    {
        if (e.ButtonState == MouseButtonState.Pressed) DragMove();
    }

    // ---------------- navigation ----------------

    private void OnNavClick(object sender, RoutedEventArgs e)
    {
        if (sender is not ToggleButton tb || tb.DataContext is not NavItem item) return;
        Vm.Navigate(item.Key);
        // The visual is driven by IsCurrent (one-way). Clicking the already-current item
        // toggles the button locally; restore it without killing the binding.
        tb.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
    }

    private void OnModuleClick(object sender, RoutedEventArgs e) => OnNavClick(sender, e);

    private void OnAuthorClick(object sender, MouseButtonEventArgs e) => Vm.Navigate("about");

    private void OnRefresh(object sender, RoutedEventArgs e)
    {
        Vm.Dashboard.Refresh();
        Vm.Inbox.Refresh();
        Vm.Analysis.Refresh();
        Vm.Reports.Refresh();
        Vm.ShowToast("界面已刷新", ToastKind.Info);
    }

    private void OnRunNow(object sender, RoutedEventArgs e)
    {
        if (Vm.RunAllCommand.CanExecute(null)) Vm.RunAllCommand.Execute(null);
    }
}
