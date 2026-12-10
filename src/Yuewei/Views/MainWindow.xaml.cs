using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using Yuewei.Services;
using Yuewei.ViewModels;

namespace Yuewei.Views;

public partial class MainWindow : Window
{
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

    private async void OnLoaded(object sender, RoutedEventArgs e)
    {
        try
        {
            ThemeService.Apply(Vm.State.Settings.Theme);
            var args = Environment.GetCommandLineArgs();
            var minimized = args.Any(a => a.Equals("--minimized", StringComparison.OrdinalIgnoreCase));

            // The layout itself (last module, focus mode, split ratios) was restored in
            // App.OnStartup before the window was shown; here we only make the chrome match.
            ApplyFocusMode(Vm.IsFocusMode, animate: false);

            Vm.Scheduler.Start();
            if (!args.Any(a => a.Equals("--capture", StringComparison.OrdinalIgnoreCase)) &&
                !args.Any(a => a.Equals("--analyze-smoke", StringComparison.OrdinalIgnoreCase)) &&
                !args.Any(a => a.Equals("--layout-smoke", StringComparison.OrdinalIgnoreCase)) &&
                !args.Any(a => a.Equals("--thread-smoke", StringComparison.OrdinalIgnoreCase)))
            {
                Vm.Queue.EnqueueAllPending();
                await Vm.Scheduler.CatchUpOnStartupAsync();
            }
            if (minimized) WindowState = WindowState.Minimized;
        }
        catch (Exception ex)
        {
            Log.Error("启动时出错：" + ex.Message);
        }
    }

    private void OnClosing(object? sender, System.ComponentModel.CancelEventArgs e)
    {
        try
        {
            Vm.State.MarkDirty("settings");
            Vm.State.SaveAllNow();
            Vm.Queue.Dispose();
            Vm.Scheduler.Stop();
        }
        catch { }
    }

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
