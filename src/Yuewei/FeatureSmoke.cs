using System.Reflection;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yuewei.Services;
using Yuewei.ViewModels;
using Yuewei.Views;

namespace Yuewei;

/// <summary>
/// Regression smoke for the v1.1 feature set:
///   · Word-like annotation layer — bold / highlight / text colour are applied to the
///     selection, serialised to Article.AnnotationXaml, and restored after page reload
///   · 提取 writes the selection into the article's 摘录 (Note)
///   · system tray — closing the window hides it (process alive, tray icon present),
///     a second instance activates the hidden window, 显示恢复窗口
///
/// Usage: Yuewei.exe --feature-smoke [--allow-multi]
/// 输出：captures/feature-report.txt + feature-*.png
/// </summary>
public static class FeatureSmoke
{
    private static readonly StringBuilder Report = new();
    private static int _failed;

    public static async Task RunAsync(MainWindow window)
    {
        var outDir = Path.Combine(AppContext.BaseDirectory, "captures");
        Directory.CreateDirectory(outDir);
        var vm = window.Vm;
        var crashPath = Path.Combine(vm.State.Store.Root, "crash.log");
        var crashBefore = File.Exists(crashPath) ? new FileInfo(crashPath).Length : 0;
        var accent = (Color)ColorConverter.ConvertFromString("#FFE96E");
        var testArticleId = "";

        Report.AppendLine("阅微 功能自检 · Elapslight");
        Report.AppendLine("=========================");

        try
        {
            vm.ResetLayout();
            vm.State.Settings.CloseToTray = true;
            await Settle(window, 500);

            // ---------- Word-like annotation ----------
            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count == 0) vm.Inbox.Refresh();
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = vm.Inbox.Items[0];
            await Settle(window, 900);

            // Start from a clean annotation state: earlier smoke runs may already have left
            // bold/highlight/note on the demo article (toggling bold twice would otherwise
            // legitimately produce Normal and fail the assertion).
            if (vm.Inbox.Selected != null)
            {
                var first = vm.Inbox.Selected.Model;
                testArticleId = first.Id;
                if (first.AnnotationXaml.Length > 0 || first.Note.Length > 0 || first.AnnotationFontSize > 0)
                {
                    first.AnnotationXaml = "";
                    first.Note = "";
                    first.AnnotationFontSize = 0;
                    vm.State.MarkDirty("articles");
                    vm.Inbox.Selected = null;
                    await Settle(window, 300);
                    vm.Inbox.Selected = vm.Inbox.Items.FirstOrDefault(x => x.Model.Id == first.Id);
                    await Settle(window, 900);
                }
            }

            var page = FindVisual<InboxPage>(window);
            Check("信息流页面已加载", page != null);
            var editor = page == null ? null : FindVisual<RichTextBox>(page);
            Check("正文使用富文本编辑器（可标注）", editor != null);

            if (page != null && editor != null && vm.Inbox.Selected != null)
            {
                var article = vm.Inbox.Selected.Model;
                var document = editor.Document;
                var plain = RichTextService.GetText(document).Trim();
                Check("编辑器载入抓取正文", plain.Length > 10, "长度 " + plain.Length);

                // select the whole body and apply bold + highlight + colour through the real handlers
                editor.Selection.Select(document.ContentStart, document.ContentEnd);
                Invoke(page, "OnToggleBold", page, new RoutedEventArgs());
                Invoke(page, "OnApplyHighlight", new MenuItem { Tag = "#FFE96E" }, new RoutedEventArgs());
                Invoke(page, "OnApplyTextColor", new MenuItem { Tag = "#D93A3A" }, new RoutedEventArgs());
                await Settle(window, 300);

                var weight = editor.Selection.GetPropertyValue(TextElement.FontWeightProperty);
                Check("加粗生效", weight is FontWeight w && w == FontWeights.Bold, weight?.ToString() ?? "null");
                var background = editor.Selection.GetPropertyValue(TextElement.BackgroundProperty);
                Check("高亮生效", background is SolidColorBrush bg && bg.Color == accent,
                    (background as SolidColorBrush)?.Color.ToString() ?? "null");
                var foreground = editor.Selection.GetPropertyValue(TextElement.ForegroundProperty);
                Check("字色生效", foreground is SolidColorBrush fg &&
                    fg.Color == (Color)ColorConverter.ConvertFromString("#D93A3A"),
                    (foreground as SolidColorBrush)?.Color.ToString() ?? "null");

                await Settle(window, 1100); // the editor debounces annotation saves by 700 ms
                Check("标注自动保存到数据模型", article.AnnotationXaml.Length > 100,
                    article.AnnotationXaml.Length + " 字符（防抖写入）");

                // ---- 字号（v1.1.1）：选中改局部，未选中改全文并记住 ----
                var sizeBox = FindVisual<ComboBox>(page, c => (c.Tag as string) == "annotation-fontsize");
                Check("工具栏提供字号选择", sizeBox != null);
                if (sizeBox != null)
                {
                    var pick17 = sizeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == "17");
                    sizeBox.SelectedItem = pick17;
                    await Settle(window, 250);
                    var size = editor.Selection.GetPropertyValue(TextElement.FontSizeProperty);
                    Check("选中文字可改字号", size is double s && Math.Abs(s - 17) < 0.01, size?.ToString() ?? "null");

                    // collapse the caret: the next pick applies to the whole body
                    editor.Selection.Select(document.ContentStart, document.ContentStart);
                    var pick20 = sizeBox.Items.OfType<ComboBoxItem>().FirstOrDefault(i => (i.Tag as string) == "19.5");
                    sizeBox.SelectedItem = pick20;
                    await Settle(window, 300);
                    Check("未选中时调整全文正文字号",
                        Math.Abs(editor.Document.FontSize - 19.5) < 0.01 &&
                        Math.Abs(article.AnnotationFontSize - 19.5) < 0.01,
                        editor.Document.FontSize.ToString("0.#") + " / 字段 " + article.AnnotationFontSize.ToString("0.#"));
                    editor.Selection.Select(document.ContentStart, document.ContentEnd);
                    var fullSize = editor.Selection.GetPropertyValue(TextElement.FontSizeProperty);
                    Check("全文文字实际跟随字号", fullSize is double fs && Math.Abs(fs - 19.5) < 0.01, fullSize?.ToString() ?? "null");
                    await Settle(window, 300);
                }

                // 提取选中 → 摘录
                editor.Selection.Select(document.ContentStart, document.ContentEnd);
                Invoke(page, "OnExtractSelection", page, new RoutedEventArgs());
                await Settle(window, 300);
                Check("提取写入摘录", !string.IsNullOrWhiteSpace(article.Note) && article.Note.Length > 10,
                    "摘录 " + article.Note.Length + " 字");
                Check("提取后摘录区域可见", vm.Inbox.Selected.HasNote);

                await Capture(window, Path.Combine(outDir, "feature-annotate.png"));

                // reload the page: annotations must come back from AnnotationXaml
                vm.Navigate("dashboard");
                await Settle(window, 500);
                vm.Navigate("inbox");
                await Settle(window, 500);
                vm.Inbox.Selected = vm.Inbox.Items.FirstOrDefault(x => x.Model.Id == article.Id);
                await Settle(window, 900);

                var page2 = FindVisual<InboxPage>(window);
                var editor2 = page2 == null ? null : FindVisual<RichTextBox>(page2);
                if (editor2 != null)
                {
                    var document2 = editor2.Document;
                    editor2.Selection.Select(document2.ContentStart, document2.ContentEnd);
                    var weight2 = editor2.Selection.GetPropertyValue(TextElement.FontWeightProperty);
                    var bg2 = editor2.Selection.GetPropertyValue(TextElement.BackgroundProperty);
                    Check("重新打开后加粗保留", weight2 is FontWeight w2 && w2 == FontWeights.Bold, weight2?.ToString() ?? "null");
                    Check("重新打开后高亮保留", bg2 is SolidColorBrush b2 && b2.Color == accent,
                        (bg2 as SolidColorBrush)?.Color.ToString() ?? "null");
                    Check("重新打开后字号保留", Math.Abs(editor2.Document.FontSize - 19.5) < 0.01,
                        editor2.Document.FontSize.ToString("0.#"));
                }
                else
                {
                    Check("重新打开后标注保留", false, "未找到编辑器");
                }

                // ---------- settings: API key plaintext / keyword entry ----------
                vm.Navigate("settings");
                await Settle(window, 900);
                var settingsPage = FindVisual<SettingsPage>(window);
                Check("设置页已加载", settingsPage != null);
                if (settingsPage != null)
                {
                    var originalKey = vm.State.Settings.ApiKey;
                    try
                    {
                        vm.State.Settings.ApiKey = "sk-smoke-0123456789abcdef";
                        vm.Navigate("dashboard");
                        await Settle(window, 300);
                        vm.Navigate("settings");
                        await Settle(window, 800);
                        settingsPage = FindVisual<SettingsPage>(window);

                        var pwd = FindVisual<PasswordBox>(settingsPage);
                        Check("API Key 以掩码显示",
                            pwd != null && pwd.Password == vm.State.Settings.ApiKey,
                            pwd == null ? "未找到掩码框" : "长度 " + pwd.Password.Length);

                        var eye = FindVisual<Button>(settingsPage, b => (b.Tag as string) == "api-key-eye");
                        Check("存在 API Key 明文切换按钮", eye != null);
                        if (eye != null && pwd != null)
                        {
                            eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Settle(window, 350);
                            var plainKey = FindVisual<TextBox>(settingsPage, t => (t.Tag as string) == "api-key-plain");
                            var contentHost = plainKey == null ? null : FindVisual<ScrollViewer>(plainKey);
                            var hostHeight = contentHost?.ActualHeight ?? 0;
                            Check("点眼睛后明文可见且内容正确",
                                plainKey != null && plainKey.IsVisible && plainKey.Text == vm.State.Settings.ApiKey,
                                plainKey == null
                                    ? "未找到明文框"
                                    : $"visible={plainKey.IsVisible} 字符={plainKey.Text.Length} 宽={plainKey.ActualWidth:0}");
                            // v1.1.2: the box used to keep Padding="11,8" inside Height=34, leaving a
                            // 16 px content host that clipped the whole line → "看不到明文".
                            Check("API Key 明文字行有足够高度（未被裁切）", hostHeight >= 12,
                                hostHeight.ToString("0.#") + " px 内容区");
                            await Capture(window, Path.Combine(outDir, "feature-settings-key.png"));
                            eye.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            await Settle(window, 250);
                        }
                    }
                    finally
                    {
                        vm.State.Settings.ApiKey = originalKey;
                    }

                    var kwBox = FindVisual<TextBox>(settingsPage, t => (t.Tag as string) == "新关键词");
                    var groupBox = FindVisual<TextBox>(settingsPage, t => (t.Tag as string) == "分组");
                    var addBtn = FindVisual<Button>(settingsPage, b => (b.Tag as string) == "keyword-add");
                    Check("关键词输入框可见", kwBox != null && kwBox.IsVisible);
                    Check("关键词添加按钮可见", addBtn != null && addBtn.IsVisible);
                    if (kwBox != null && groupBox != null && addBtn != null)
                    {
                        kwBox.Text = "冒烟测试关键词";
                        groupBox.Text = "测试";
                        kwBox.BringIntoView();
                        await Settle(window, 450);
                        var kwHost = FindVisual<ScrollViewer>(kwBox);
                        Check("关键词输入文字行有足够高度（未被裁切）", (kwHost?.ActualHeight ?? 0) >= 14,
                            (kwHost?.ActualHeight ?? 0).ToString("0.#") + " px 内容区");
                        await Capture(window, Path.Combine(outDir, "feature-settings-keywords-input.png"));
                        addBtn.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        await Settle(window, 700);
                        Check("新增关键词写入数据", vm.State.Keywords.Any(k => k.Text == "冒烟测试关键词"));
                        var chip = FindVisual<TextBlock>(settingsPage, tb => tb.Text == "冒烟测试关键词");
                        Check("新增关键词显示在页面", chip != null,
                            chip == null ? "列表里没有新词" : "已渲染");
                        await Capture(window, Path.Combine(outDir, "feature-settings-keywords.png"));
                        var victim = vm.State.Keywords.FirstOrDefault(k => k.Text == "冒烟测试关键词");
                        if (victim != null) vm.Settings.RemoveKeyword(victim);
                        vm.State.MarkDirty("keywords");
                        kwBox.Text = "";
                        groupBox.Text = "";
                    }
                }

                // ---------- v1.2.0: digest schedule + crawl publish-date window ----------
                if (settingsPage != null)
                {
                    var digestTimeBox = FindVisual<TextBox>(settingsPage, t => t.Name == "DigestTimeBox");
                    Check("设置页有简报生成时间",
                        digestTimeBox != null && digestTimeBox.Text == vm.State.Settings.DigestTime,
                        digestTimeBox == null ? "未找到" : digestTimeBox.Text);

                    var modeBox = FindVisual<ComboBox>(settingsPage, c => c.Name == "CrawlDateModeBox");
                    Check("设置页有抓取日期范围选择",
                        modeBox != null && modeBox.Items.Count == 6,
                        modeBox == null ? "未找到" : modeBox.Items.Count + " 项");

                    var oldMode = vm.Settings.CrawlDateModeIndex;
                    var oldFrom = vm.Settings.CrawlDateFrom;
                    var oldTo = vm.Settings.CrawlDateTo;
                    try
                    {
                        vm.Settings.CrawlDateModeIndex = 1; // 今天发布
                        await Settle(window, 150);
                        var todayWindow = CrawlWindow.FromSettings(vm.State.Settings);
                        Check("抓取日期范围可选「今天发布」", todayWindow.Contains(DateTime.Today),
                            vm.Settings.CrawlWindowHint);

                        vm.Settings.CrawlDateModeIndex = 5; // 自定义
                        vm.Settings.CrawlDateFrom = "2026-01-01";
                        vm.Settings.CrawlDateTo = "2026-01-31";
                        await Settle(window, 150);
                        var customWindow = CrawlWindow.FromSettings(vm.State.Settings);
                        Check("抓取日期范围可自定义时间段",
                            customWindow.Contains(new DateTime(2026, 1, 15)) &&
                            !customWindow.Contains(new DateTime(2026, 2, 1)),
                            vm.Settings.CrawlWindowHint);
                    }
                    finally
                    {
                        vm.Settings.CrawlDateModeIndex = oldMode;
                        vm.Settings.CrawlDateFrom = oldFrom;
                        vm.Settings.CrawlDateTo = oldTo;
                    }
                }

                // ---------- digest: must generate even when the AI answers nothing ----------
                var savedKey = vm.State.Settings.ApiKey;
                try
                {
                    vm.State.Settings.ApiKey = "";
                    vm.Ai.Reset();
                    // v1.2.0 digest summarises articles *published* that day, so digest the newest
                    // publish day present in the demo data (not the fetch day).
                    var digestDay = vm.State.SnapshotArticles()
                        .Select(a => (a.PublishedAt ?? a.FetchedAt).Date)
                        .DefaultIfEmpty(DateTime.Today)
                        .Max();
                    var digest = await vm.Runner.GenerateDigestAsync(digestDay);
                    Check("无 AI 时也能生成简报（本地汇总）",
                        digest != null && digest.Markdown.Contains("每日简报") && digest.Model.Contains("本地汇总"),
                        digest == null
                            ? "null（" + vm.Runner.Progress.Message + "）"
                            : digest.Model + " / " + digest.ArticleCount + " 条");
                    Check("本地简报写入简报历史",
                        digest != null && vm.State.Digests.Any(d => d.Id == digest.Id));
                }
                finally
                {
                    vm.State.Settings.ApiKey = savedKey;
                    vm.Ai.Reset();
                }

                // ---------- v1.2.0: 20:00 自动简报路径（测试钩子，不等到 20 点） ----------
                var savedKey2 = vm.State.Settings.ApiKey;
                var savedLastDigest = vm.State.Settings.LastDigestDate;
                Yuewei.Models.Article? autoArticle = null;
                try
                {
                    vm.State.Settings.ApiKey = "";
                    vm.Ai.Reset();
                    var now = DateTime.Now;
                    autoArticle = new Yuewei.Models.Article
                    {
                        Title = "自动简报测试条目",
                        Url = "https://example.gov.cn/auto-digest-" + Guid.NewGuid().ToString("N"),
                        SiteName = "测试信息源",
                        SourceCategory = "国家政策",
                        PublishedAt = now,
                        FetchedAt = now,
                        Summary = "自动简报测试摘要：用于验证 20:00 自动生成路径。",
                        Relevance = 4,
                        AnalysisState = Yuewei.Models.AnalysisState.Done
                    };
                    vm.State.AddArticle(autoArticle, out _);
                    vm.State.Settings.DigestAutoEnabled = true;
                    vm.State.Settings.DigestTime = "20:00";
                    vm.State.Settings.LastDigestDate = "";
                    await vm.Scheduler.RunDigestOnceAsync(DateTime.Now);
                    await Settle(window, 700);

                    var todayLabel = DateTime.Today.ToString("yyyy-MM-dd");
                    var autoDigest = vm.State.Digests.FirstOrDefault(d => d.Date == todayLabel);
                    Check("20:00 自动简报路径可生成当天简报", autoDigest != null, autoDigest?.Model ?? "null");
                    Check("自动简报只汇总当天发布的信息",
                        autoDigest != null && autoDigest.Markdown.Contains("自动简报测试条目"));
                    Check("自动简报记录今日已生成", vm.State.Settings.LastDigestDate == todayLabel,
                        vm.State.Settings.LastDigestDate);
                    if (autoDigest != null) vm.State.RemoveDigest(autoDigest);
                }
                finally
                {
                    if (autoArticle != null) vm.State.RemoveArticle(autoArticle);
                    vm.State.Settings.LastDigestDate = savedLastDigest;
                    vm.State.Settings.DigestAutoEnabled = true;
                    vm.State.Settings.DigestTime = "20:00";
                    vm.State.Settings.ApiKey = savedKey2;
                    vm.Ai.Reset();
                }

                // ---------- tray ----------
                Check("托盘图标已创建", window.TrayVisible);

                window.Close();
                await Settle(window, 800);
                Check("关闭窗口后收回到托盘", !window.IsVisible && window.TrayVisible,
                    "visible=" + window.IsVisible + " tray=" + window.TrayVisible);

                // a second launch would call this; posting to our own window must restore it
                SingleInstance.ActivateExisting();
                await Settle(window, 900);
                Check("再次启动实例能唤回窗口", window.IsVisible);

                window.Close();
                await Settle(window, 600);
                Check("恢复后再次关闭仍进托盘", !window.IsVisible && window.TrayVisible);

                window.ShowFromTray();
                await Settle(window, 500);
                Check("托盘可恢复窗口", window.IsVisible);
                await Capture(window, Path.Combine(outDir, "feature-tray.png"));
            }
        }
        catch (Exception ex)
        {
            _failed++;
            Report.AppendLine("EXCEPTION: " + ex);
        }
        finally
        {
            // remove test annotations so repeated runs start clean
            if (testArticleId.Length > 0)
            {
                try
                {
                    var victim = vm.State.SnapshotArticles().FirstOrDefault(a => a.Id == testArticleId);
                    if (victim != null)
                    {
                        victim.AnnotationXaml = "";
                        victim.Note = "";
                        victim.AnnotationFontSize = 0;
                        vm.State.MarkDirty("articles");
                        vm.State.SaveAllNow();
                    }
                }
                catch { }
            }

            var crashed = File.Exists(crashPath) && new FileInfo(crashPath).Length > crashBefore;
            if (crashed) _failed++;
            Report.AppendLine();
            Report.AppendLine("crash.log: " + (crashed ? "存在新增内容" : "无新增 ✓"));
            Report.AppendLine("结论     : " + (_failed == 0 ? "全部通过 ✓" : "存在失败项 ✗"));
            try { File.WriteAllText(Path.Combine(outDir, "feature-report.txt"), Report.ToString(), Encoding.UTF8); } catch { }
            window.DisposeTray();
            window.AllowExit();
            Application.Current.Shutdown(_failed == 0 ? 0 : 2);
        }
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (!ok) _failed++;
        Report.AppendLine((ok ? "  ✓ " : "  ✗ ") + name + (string.IsNullOrWhiteSpace(detail) ? "" : "  [" + detail + "]"));
    }

    private static void Invoke(object target, string method, params object[] args)
    {
        var info = target.GetType().GetMethod(method, BindingFlags.NonPublic | BindingFlags.Instance);
        info?.Invoke(target, args);
    }

    private static T? FindVisual<T>(DependencyObject root, Func<T, bool>? predicate = null, int depth = 0)
        where T : DependencyObject
    {
        if (depth > 80) return null;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match && (predicate == null || predicate(match))) return match;
            var found = FindVisual(child, predicate, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    private static async Task Settle(Window window, int millis)
    {
        await Task.Delay(millis);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(70);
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
            var encoder = new PngBitmapEncoder();
            encoder.Frames.Add(BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            encoder.Save(fs);
        }
        catch { }
        return Task.CompletedTask;
    }
}
