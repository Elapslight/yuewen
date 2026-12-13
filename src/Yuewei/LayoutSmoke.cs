using System.Diagnostics;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yuewei.Controls;
using Yuewei.ViewModels;
using Yuewei.Views;

namespace Yuewei;

/// <summary>
/// Headless verification for the modular shell (v1.0.5):
///
///   · 专注模式：侧栏折叠为 0、页头出现模块切换器、F11/Esc 的状态可恢复
///   · 分栏比例：拖动/绑定后左右实际占比正确，窗口缩放后比例保持
///   · 阅读模式：详情/结果可以占满模块（左栏宽度归零、分隔条隐藏）
///   · 持久化：比例、最后模块、专注模式写入 settings.json
///
/// Usage: Yuewei.exe --layout-smoke [--allow-multi]
/// 输出：captures/layout-report.txt + captures/layout-*.png
/// </summary>
public static class LayoutSmoke
{
    private static readonly StringBuilder Report = new();
    private static int _passed;
    private static int _failed;

    public static async Task RunAsync(MainWindow window)
    {
        var outDir = Path.Combine(AppContext.BaseDirectory, "captures");
        Directory.CreateDirectory(outDir);
        var vm = window.Vm;
        var sw = Stopwatch.StartNew();

        Report.AppendLine("阅微 布局自检 · Elapslight");
        Report.AppendLine("==========================");

        try
        {
            // ---------- 0. 已知起点 ----------
            vm.ResetLayout();
            await Idle(window);
            Check("初始为普通模式", !vm.IsFocusMode);
            Check("初始侧栏可见", window.Sidebar.Visibility == Visibility.Visible && window.Sidebar.ActualWidth > 200,
                $"width={window.Sidebar.ActualWidth:F0}");
            Check("模块清单完整（5+2）", vm.AllNavItems.Count == 7, string.Join(",", vm.AllNavItems.Select(n => n.Key)));

            // Sidebar navigation was refactored from RadioButton to a ToggleButton driven by
            // NavItem.IsCurrent — click the real button once to verify the wiring.
            var sidebarReports = FindNavToggle(window, "reports");
            Check("侧栏导航按钮存在", sidebarReports != null);
            sidebarReports?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Idle(window);
            Check("点击侧栏切换页面", vm.Current is ReportsViewModel, vm.Current?.GetType().Name ?? "null");
            var sidebarHome = FindNavToggle(window, "dashboard");
            sidebarHome?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Idle(window);

            // ---------- 1. 专注模式 ----------
            // Click the real header button (not the view-model) so the Click wiring is verified too.
            var focusBtn = window.FindName("FocusBtn") as System.Windows.Controls.Button;
            Check("页头有专注按钮", focusBtn != null);
            focusBtn?.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            await Idle(window, 420);
            Check("点击进入专注模式", vm.IsFocusMode);
            Check("侧栏完全折叠（0 宽度）", window.Sidebar.Visibility == Visibility.Collapsed && window.Sidebar.ActualWidth < 1,
                $"width={window.Sidebar.ActualWidth:F1}");
            Check("页头切换为模块切换器", window.FocusLabel.Text == "退出专注", window.FocusLabel.Text);

            var inboxModule = FindModuleToggle(window, "inbox");
            Check("专注页头有模块切换按钮", inboxModule != null);
            inboxModule?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ToggleButton.ClickEvent));
            await Idle(window);
            Check("点击模块按钮切换页面", vm.Current is InboxViewModel, vm.Current?.GetType().Name ?? "null");
            Check("模块高亮唯一", vm.AllNavItems.Count(n => n.IsCurrent) == 1 &&
                                   vm.AllNavItems.First(n => n.IsCurrent).Key == "inbox");

            // ---------- 2. 信息流分栏比例 ----------
            if (vm.Inbox.Items.Count == 0) vm.Inbox.Refresh();
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = vm.Inbox.Items[0];
            await Idle(window);
            var inboxSplit = FindSplitPane((DependencyObject)window.Content);
            Check("信息流使用分栏", inboxSplit != null);
            if (inboxSplit != null)
            {
                Check("选中后详情列出现", inboxSplit.IsGripVisible);
                vm.State.Settings.InboxSplit = 0.70;
                await Idle(window);
                Check("左栏占比 70%", Math.Abs(inboxSplit.LeftFraction - 0.70) < 0.04,
                    $"actual={inboxSplit.LeftFraction:F3}");

                window.Width = 1520;
                await Idle(window, 450);
                Check("窗口缩放后比例保持", Math.Abs(inboxSplit.LeftFraction - 0.70) < 0.04,
                    $"actual={inboxSplit.LeftFraction:F3}");
                window.Width = 1360;
                await Idle(window, 400);

                vm.State.Settings.InboxSplit = 0.02; // setter 会夹到 0.2
                await Idle(window);
                Check("比例下界被夹紧", Math.Abs(inboxSplit.Ratio - 0.20) < 0.001, $"ratio={inboxSplit.Ratio:F3}");
                Check("左栏不低于最小宽度", inboxSplit.LeftFraction > 0.18 && inboxSplit.LeftFraction <= 0.70,
                    $"actual={inboxSplit.LeftFraction:F3}");
                vm.State.Settings.InboxSplit = 0.58;
                await Idle(window);

                // keyboard micro-adjust (our handler replaces the GridSplitter's pixel-based one)
                var grip = inboxSplit.FindName("Grip") as GridSplitter;
                var source = grip != null ? PresentationSource.FromVisual(grip) : null;
                if (grip != null && source != null)
                {
                    grip.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, source, 0, Key.Left)
                    {
                        RoutedEvent = Keyboard.PreviewKeyDownEvent
                    });
                    await Idle(window);
                    Check("方向键微调分栏比例", Math.Abs(inboxSplit.Ratio - 0.56) < 0.005,
                        $"ratio={inboxSplit.Ratio:F3}");
                }

                // double-click the grip restores the default ratio
                vm.State.Settings.InboxSplit = 0.70;
                await Idle(window);
                ResetGripByDoubleClick(inboxSplit, grip);
                await Idle(window);
                Check("双击分隔条还原默认比例",
                    Math.Abs(inboxSplit.Ratio - 0.58) < 0.01 && Math.Abs(inboxSplit.LeftFraction - 0.58) < 0.04,
                    $"ratio={inboxSplit.Ratio:F3} left={inboxSplit.LeftFraction:F3}");

                // ---------- 3. 阅读模式（详情占满模块） ----------
                vm.Inbox.IsDetailOnly = true;
                await Idle(window);
                Check("阅读模式隐藏列表", inboxSplit.RightMaximized && !inboxSplit.IsGripVisible);
                Check("阅读模式左栏宽度为 0", inboxSplit.LeftFraction < 0.01, $"left={inboxSplit.LeftFraction:F3}");
                await Capture(window, Path.Combine(outDir, "layout-inbox-reader.png"));

                vm.Inbox.IsDetailOnly = false;
                await Idle(window);
                Check("退出阅读模式恢复分栏", inboxSplit.IsGripVisible &&
                                             Math.Abs(inboxSplit.LeftFraction - 0.58) < 0.05,
                    $"actual={inboxSplit.LeftFraction:F3}");
            }

            // ---------- 3b. 详情页：AI 结果 / 正文 可调占比，且可左右并排（v1.5.0） ----------
            var analyzed = vm.Inbox.Items.FirstOrDefault(i => i.HasAnalysis);
            Check("信息流中存在已分析条目", analyzed != null);
            if (analyzed != null)
            {
                vm.Inbox.IsDetailOnly = true;
                vm.Inbox.Selected = analyzed;
                await Idle(window, 550);
                var detailSplit = FindSplitPaneByTag((DependencyObject)window.Content, "detail-split");
                Check("详情页 AI/正文 使用分栏", detailSplit != null);
                if (detailSplit != null)
                {
                    Check("详情默认上下排列", detailSplit.Orientation == Orientation.Vertical);
                    Check("详情分隔条可见（上下）", detailSplit.IsGripVisible);

                    vm.State.Settings.DetailSplit = 0.55;
                    await Idle(window);
                    Check("AI 结果占比 55%（上下）", Math.Abs(detailSplit.LeftFraction - 0.55) < 0.05,
                        $"actual={detailSplit.LeftFraction:F3}");

                    vm.Inbox.ToggleDetailLayout();
                    await Idle(window, 550);
                    Check("切换为左右并排", detailSplit.Orientation == Orientation.Horizontal && detailSplit.IsGripVisible);
                    Check("左右并排后比例保持", Math.Abs(detailSplit.LeftFraction - 0.55) < 0.05,
                        $"actual={detailSplit.LeftFraction:F3}");
                    Check("布局切换写入设置", vm.State.Settings.DetailSideBySide);
                    Check("页头显示「排版：左右」", FindButtonByContent(window, "排版：左右") != null);
                    await Capture(window, Path.Combine(outDir, "layout-inbox-side-by-side.png"));

                    // 普通（列表 + 详情）分栏下也能左右并排，不会被最小宽度挤坏
                    vm.Inbox.IsDetailOnly = false;
                    await Idle(window, 500);
                    Check("普通分栏下左右并排仍可用",
                        detailSplit.Orientation == Orientation.Horizontal && detailSplit.IsGripVisible &&
                        detailSplit.LeftFraction > 0.12,
                        $"left={detailSplit.LeftFraction:F3}");
                    await Capture(window, Path.Combine(outDir, "layout-inbox-side-by-side-normal.png"));
                    vm.Inbox.IsDetailOnly = true;
                    await Idle(window, 450);

                    vm.Inbox.ToggleDetailLayout();
                    await Idle(window, 550);
                    Check("切回上下排列", detailSplit.Orientation == Orientation.Vertical &&
                                         !vm.State.Settings.DetailSideBySide);
                    Check("切回后分隔条仍可用", detailSplit.IsGripVisible);
                }
                vm.State.Settings.DetailSplit = 0.32;
                vm.Inbox.IsDetailOnly = false;
                await Idle(window);
            }

            await Capture(window, Path.Combine(outDir, "layout-focus-inbox.png"));

            vm.Navigate("dashboard");
            await Idle(window, 450);
            await Capture(window, Path.Combine(outDir, "layout-focus-dashboard.png"));

            // ---------- 4. 其余模块分栏 ----------
            vm.Navigate("reports");
            await Idle(window);
            var reportsSplit = FindSplitPane((DependencyObject)window.Content);
            Check("简报使用分栏", reportsSplit != null);
            if (reportsSplit != null)
            {
                vm.State.Settings.ReportsSplit = 0.42;
                await Idle(window);
                Check("简报左栏占比 42%", Math.Abs(reportsSplit.LeftFraction - 0.42) < 0.04,
                    $"actual={reportsSplit.LeftFraction:F3}");
            }
            await Capture(window, Path.Combine(outDir, "layout-reports-split.png"));

            vm.Navigate("studio");
            await Idle(window);
            var studioSplit = FindSplitPane((DependencyObject)window.Content);
            Check("工作台使用分栏", studioSplit != null);
            if (studioSplit != null)
            {
                vm.State.Settings.StudioSplit = 0.66;
                await Idle(window);
                Check("工作台左栏占比 66%", Math.Abs(studioSplit.LeftFraction - 0.66) < 0.04,
                    $"actual={studioSplit.LeftFraction:F3}");
                vm.Studio.IsResultOnly = true;
                await Idle(window);
                Check("无结果时不进入结果阅读模式", !vm.Studio.IsResultOnly);
            }
            await Capture(window, Path.Combine(outDir, "layout-studio-split.png"));

            // ---------- 5. 退出专注 ----------
            focusBtn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            await Idle(window, 420);
            Check("再次点击退出专注模式", !vm.IsFocusMode);
            Check("侧栏恢复 236px", window.Sidebar.Visibility == Visibility.Visible &&
                                   Math.Abs(window.Sidebar.ActualWidth - 236) < 2,
                $"width={window.Sidebar.ActualWidth:F1}");

            // ---------- 6. 持久化 ----------
            vm.State.MarkDirty("settings");
            vm.State.SaveAllNow();
            CheckSettingsFile(vm);

            // ---------- 6b. 下次启动恢复布局（与 App.OnStartup 同一入口） ----------
            vm.State.Settings.LastModule = "analysis";
            vm.State.Settings.FocusMode = true;
            vm.State.Settings.InboxSplit = 0.61;
            vm.RestoreLayout();
            await Idle(window, 420);
            Check("恢复上次模块与专注模式", vm.Current is AnalysisViewModel && vm.IsFocusMode,
                $"{vm.Current?.GetType().Name ?? "null"} focus={vm.IsFocusMode}");
            Check("恢复专注模式后侧栏仍折叠", window.Sidebar.ActualWidth < 1, $"width={window.Sidebar.ActualWidth:F1}");
            Check("恢复分栏比例", Math.Abs(vm.State.Settings.InboxSplit - 0.61) < 0.01,
                vm.State.Settings.InboxSplit.ToString("F3"));
            vm.SetFocusMode(false, persist: false, silent: true);
            vm.ResetLayout();
            await Idle(window, 420);

            // ---------- 6c. 最小窗口（1080×680）下的专注模式 ----------
            window.Width = 1080;
            window.Height = 680;
            await Idle(window, 450);
            focusBtn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = vm.Inbox.Items[0];
            await Idle(window, 600);
            Check("最小窗口下专注模式仍成立", vm.IsFocusMode && window.Sidebar.ActualWidth < 1);
            Check("最小窗口下分栏可用", FindSplitPane((DependencyObject)window.Content)?.IsGripVisible == true);
            Check("最小窗口下页头专注按钮可见", window.FocusBtn.ActualWidth > 0);
            await Capture(window, Path.Combine(outDir, "layout-min-focus.png"));
            focusBtn?.RaiseEvent(new RoutedEventArgs(System.Windows.Controls.Primitives.ButtonBase.ClickEvent));
            window.Width = 1360;
            window.Height = 860;
            await Idle(window, 500);

            // ---------- 7. 收尾截图（普通模式） ----------
            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = vm.Inbox.Items[0];
            vm.State.Settings.InboxSplit = 0.58;
            await Idle(window, 550);
            await Capture(window, Path.Combine(outDir, "layout-inbox-split.png"));

            vm.Navigate("dashboard");
            await Idle(window, 500);
        }
        catch (Exception ex)
        {
            Report.AppendLine("EXCEPTION: " + ex);
            _failed++;
        }
        finally
        {
            var crashPath = Path.Combine(vm.State.Store.Root, "crash.log");
            var crashed = File.Exists(crashPath);
            Report.AppendLine();
            Report.AppendLine($"耗时   : {sw.Elapsed.TotalSeconds:F1}s");
            Report.AppendLine($"通过   : {_passed}");
            Report.AppendLine($"失败   : {_failed}");
            Report.AppendLine("crash.log: " + (crashed ? "存在（界面线程出现过未处理异常）" : "不存在 ✓"));
            if (crashed)
            {
                try { Report.AppendLine(File.ReadAllText(crashPath)); } catch { }
            }
            Report.AppendLine(_failed == 0 ? "结论   : 全部通过 ✓" : "结论   : 存在失败项 ✗");
            try { File.WriteAllText(Path.Combine(outDir, "layout-report.txt"), Report.ToString(), Encoding.UTF8); } catch { }
            Application.Current.Shutdown(_failed == 0 ? 0 : 2);
        }
    }

    private static void CheckSettingsFile(MainViewModel vm)
    {
        try
        {
            var path = vm.State.Store.SettingsFile;
            using var doc = JsonDocument.Parse(File.ReadAllText(path));
            var root = doc.RootElement;
            var inbox = root.GetProperty("InboxSplit").GetDouble();
            var reports = root.GetProperty("ReportsSplit").GetDouble();
            var studio = root.GetProperty("StudioSplit").GetDouble();
            var last = root.GetProperty("LastModule").GetString();
            var focus = root.GetProperty("FocusMode").GetBoolean();
            Check("settings.json 保存分栏比例",
                Math.Abs(inbox - 0.58) < 0.01 && Math.Abs(reports - 0.42) < 0.01 && Math.Abs(studio - 0.66) < 0.01,
                $"inbox={inbox:F3} reports={reports:F3} studio={studio:F3}");
            Check("settings.json 保存最后模块", last == "studio", last ?? "(null)");
            Check("settings.json 保存专注模式", !focus, focus.ToString());
        }
        catch (Exception ex)
        {
            Check("settings.json 可读", false, ex.Message);
        }
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) _passed++; else _failed++;
        Report.AppendLine((ok ? "  ✓ " : "  ✗ ") + name + (string.IsNullOrWhiteSpace(detail) ? "" : "  [" + detail + "]"));
    }

    private static async Task Idle(Window window, int millis = 380)
    {
        await Task.Delay(millis);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(80);
    }

    private static SplitPane? FindSplitPane(DependencyObject root, int depth = 0)
    {
        if (depth > 60) return null;
        if (root is SplitPane pane) return pane;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindSplitPane(VisualTreeHelper.GetChild(root, i), depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Finds a SplitPane by its Tag (names inside SplitPane content are not addressable).</summary>
    private static SplitPane? FindSplitPaneByTag(DependencyObject root, string tag, int depth = 0)
    {
        if (depth > 80) return null;
        if (root is SplitPane pane && (pane.Tag as string) == tag) return pane;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindSplitPaneByTag(VisualTreeHelper.GetChild(root, i), tag, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Finds a Button by its text content (the detail header's 上下 / 左右 toggle).</summary>
    private static Button? FindButtonByContent(DependencyObject root, string content, int depth = 0)
    {
        if (depth > 80) return null;
        if (root is Button button && button.Content is string text && text == content) return button;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindButtonByContent(VisualTreeHelper.GetChild(root, i), content, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Finds a focus-mode header switcher button (BtnModule) for a module key.</summary>
    private static ToggleButton? FindModuleToggle(DependencyObject root, string key, int depth = 0)
    {
        if (depth > 80) return null;
        var moduleStyle = Application.Current?.TryFindResource("BtnModule") as Style;
        if (root is ToggleButton tb && tb.DataContext is NavItem item && item.Key == key && tb.Style == moduleStyle)
            return tb;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindModuleToggle(VisualTreeHelper.GetChild(root, i), key, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Finds a sidebar navigation button (NavButton style) for a module key.</summary>
    private static ToggleButton? FindNavToggle(DependencyObject root, string key, int depth = 0)
    {
        if (depth > 80) return null;
        var navStyle = Application.Current?.TryFindResource("NavButton") as Style;
        if (root is ToggleButton tb && tb.DataContext is NavItem item && item.Key == key && tb.Style == navStyle)
            return tb;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var found = FindNavToggle(VisualTreeHelper.GetChild(root, i), key, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>Invokes the SplitPane double-click handler with a synthetic ClickCount=2 event.
    /// (MouseButtonEventArgs.ClickCount has no public setter, hence the reflection.)</summary>
    private static void ResetGripByDoubleClick(SplitPane pane, GridSplitter? grip)
    {
        if (grip == null) return;
        try
        {
            var args = new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent
            };
            typeof(MouseButtonEventArgs).GetProperty("ClickCount")?.SetValue(args, 2);
            var method = typeof(SplitPane).GetMethod("OnGripPreviewMouseDown",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
            method?.Invoke(pane, new object[] { grip, args });
        }
        catch (Exception ex)
        {
            Report.AppendLine("  (双击模拟失败：" + ex.Message + ")");
        }
    }

    private static Task Capture(Window window, string path)
    {
        try
        {
            var root = (Visual)window.Content;
            var w = (int)Math.Max(1, window.ActualWidth);
            var h = (int)Math.Max(1, window.ActualHeight);
            var bmp = new RenderTargetBitmap(w, h, 96, 96, PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new PngBitmapEncoder();
            enc.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        catch (Exception ex)
        {
            Report.AppendLine("  (截图失败：" + ex.Message + ")");
        }
        return Task.CompletedTask;
    }
}
