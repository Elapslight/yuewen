using System.IO;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yuewei.ViewModels;
using Yuewei.Views;

namespace Yuewei;

/// <summary>Renders every page to PNG so the layout can be verified without a human at the screen.
/// Used by `Yuewei.exe --capture` (dev/verification aid, not part of the normal flow).</summary>
public static class CaptureService
{
    public static async Task RunAsync(MainWindow window)
    {
        var outDir = Path.Combine(AppContext.BaseDirectory, "captures");
        Directory.CreateDirectory(outDir);
        try
        {
            window.WindowState = WindowState.Normal;
            window.Width = 1360;
            window.Height = 900;
            await Task.Delay(1200);

            var vm = window.Vm;
            vm.ResetLayout();

            // deterministic demo settings for documentation screenshots (dev data folder only)
            var settings = vm.State.Settings;
            settings.FilterEnabled = true;
            settings.FilterPreScreenWithAI = true;
            settings.AutoAnalyzeNew = true;
            settings.CloseToTray = true;
            settings.BaseUrl = "https://api.deepseek.com/v1";
            settings.Model = "deepseek-chat";
            settings.ApiKey = "sk-demo-0123456789abcdefghijklmn";
            settings.DailyAiBudget = 60;
            settings.AnalysisConcurrency = 2;
            vm.State.MarkDirty("settings");

            var keys = new[] { "dashboard", "inbox", "analysis", "reports", "studio", "settings", "about" };
            foreach (var key in keys)
            {
                vm.Navigate(key);
                await Task.Delay(650);
                if (key == "inbox" && vm.Inbox.Items.Count > 0)
                {
                    // show the master-detail layout with an *analysed* article, so the docs
                    // screenshot also shows the AI result annotation block
                    vm.Inbox.Selected = DemoArticle(vm) ?? vm.Inbox.Items[0];
                    await Task.Delay(400);
                }
                Capture(window, Path.Combine(outDir, key + ".png"));
            }

            // ---- v1.2.0: 设置页下半部分（简报时间 / 抓取日期范围） ----
            vm.Navigate("settings");
            await Task.Delay(700);
            var scroll = FindVisual<System.Windows.Controls.ScrollViewer>(window);
            if (scroll != null)
            {
                scroll.ScrollToVerticalOffset(scroll.ScrollableHeight * 0.62);
                await Task.Delay(450);
                Capture(window, Path.Combine(outDir, "settings-schedule.png"));
                scroll.ScrollToEnd();
                await Task.Delay(450);
                Capture(window, Path.Combine(outDir, "settings-crawl-window.png"));
            }

            // ---- 模块化布局：阅读模式 / 专注模式 ----
            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = DemoArticle(vm) ?? vm.Inbox.Items[0];
            await Task.Delay(500);
            vm.Inbox.IsDetailOnly = true;
            await Task.Delay(500);
            Capture(window, Path.Combine(outDir, "inbox-reader.png"));
            vm.Inbox.IsDetailOnly = false;

            vm.SetFocusMode(true, persist: false, silent: true);
            vm.Navigate("dashboard");
            await Task.Delay(700);
            Capture(window, Path.Combine(outDir, "focus-dashboard.png"));

            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = DemoArticle(vm) ?? vm.Inbox.Items[0];
            await Task.Delay(600);
            Capture(window, Path.Combine(outDir, "focus-inbox.png"));

            vm.SetFocusMode(false, persist: false, silent: true);
            await Task.Delay(450);
            vm.ResetLayout();
            await Task.Delay(450);

            // ---- 富文本标注（Word 式高亮/字色/加粗） ----
            ApplyDemoAnnotation(vm);
            vm.Navigate("dashboard");
            await Task.Delay(400);
            vm.Navigate("inbox");
            if (vm.Inbox.Items.Count > 0) vm.Inbox.Selected = DemoArticle(vm) ?? vm.Inbox.Items[0];
            await Task.Delay(900);
            Capture(window, Path.Combine(outDir, "annotate.png"));

            // ---- v1.5.0: AI 结果 / 正文 左右并排（阅读模式下空间更充足） ----
            vm.Inbox.IsDetailOnly = true;
            vm.State.Settings.DetailSideBySide = true;
            vm.State.Settings.DetailSplit = 0.38;
            await Task.Delay(700);
            Capture(window, Path.Combine(outDir, "inbox-side-by-side.png"));
            vm.State.Settings.DetailSideBySide = false;
            vm.State.Settings.DetailSplit = 0.32;
            vm.Inbox.IsDetailOnly = false;
            await Task.Delay(300);

            // dark variant of the dashboard
            Services.ThemeService.ApplyDark(true);
            vm.Navigate("dashboard");
            vm.State.Settings.InboxSplit = 0.58;
            vm.State.Settings.ReportsSplit = 0.28;
            vm.State.Settings.StudioSplit = 0.50;
            await Task.Delay(700);
            Capture(window, Path.Combine(outDir, "dashboard-dark.png"));

            // dark Markdown preview: verifies the theme re-binding still finds the viewer
            // after the reports page moved into the modular split pane
            vm.Navigate("reports");
            await Task.Delay(800);
            Capture(window, Path.Combine(outDir, "reports-dark.png"));

            // toast + running-state composition (verifies the non-blocking banner)
            Services.ThemeService.ApplyDark(false);
            vm.Navigate("dashboard");
            await Task.Delay(500);
            vm.ShowToast("抓取完成：新增 6 条，分析 6 条", ToastKind.Success);
            vm.ShowToast("未配置 AI 接口：本轮只抓取，配置后可在「AI 分析」页补做", ToastKind.Warning, 8);
            vm.IsBusy = true;
            await Task.Delay(600);
            Capture(window, Path.Combine(outDir, "toast.png"));
            vm.IsBusy = false;
        }
        catch (Exception ex)
        {
            try { File.WriteAllText(Path.Combine(outDir, "capture-error.txt"), ex.ToString()); } catch { }
        }
        finally
        {
            Application.Current.Shutdown(0);
        }
    }

    private static void Capture(Window window, string path)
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

    private static T? FindVisual<T>(DependencyObject root, int depth = 0) where T : DependencyObject
    {
        if (depth > 60) return null;
        var count = VisualTreeHelper.GetChildrenCount(root);
        for (var i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(root, i);
            if (child is T match) return match;
            var found = FindVisual<T>(child, depth + 1);
            if (found != null) return found;
        }
        return null;
    }

    /// <summary>The article used for docs screenshots: an analysed one, so the AI result block is visible.</summary>
    private static ArticleView? DemoArticle(MainViewModel vm) =>
        vm.Inbox.Items.FirstOrDefault(x => x.Model.AnalysisState == Models.AnalysisState.Done)
        ?? vm.Inbox.Items.FirstOrDefault();

    /// <summary>Annotates the demo article so the docs screenshot shows the Word-like tools.</summary>
    private static void ApplyDemoAnnotation(MainViewModel vm)
    {
        var view = DemoArticle(vm);
        if (view == null) return;
        var article = view.Model;
        var doc = Services.RichTextService.BuildDocument(null, article.Content, 15);
        var length = Services.RichTextService.GetText(doc).Length;
        if (length > 18)
        {
            var end = doc.ContentStart.GetPositionAtOffset(Math.Min(30, length)) ?? doc.ContentEnd;
            var range = new TextRange(doc.ContentStart, end);
            range.ApplyPropertyValue(TextElement.BackgroundProperty,
                new SolidColorBrush((Color)ColorConverter.ConvertFromString("#FFE96E")));
            range.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        }
        article.AnnotationXaml = Services.RichTextService.ToXaml(doc);
        article.AnnotationFontSize = 15;

        // v1.4.0: show that the AI result block is annotatable too
        var analysis = Services.RichTextService.BuildAnalysisDocument(null, article.Summary,
            article.KeyPoints, 13.5);
        var analysisText = Services.RichTextService.GetText(analysis);
        if (analysisText.Length > 10)
        {
            var end = analysis.ContentStart.GetPositionAtOffset(Math.Min(36, analysisText.Length))
                      ?? analysis.ContentEnd;
            var range = new TextRange(analysis.ContentStart, end);
            range.ApplyPropertyValue(TextElement.BackgroundProperty,
                new SolidColorBrush((Color)ColorConverter.ConvertFromString("#A8E6A1")));
            range.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.SemiBold);
            article.AnalysisXaml = Services.RichTextService.ToXaml(analysis);
        }
        vm.State.MarkDirty("articles");
    }

    /// <summary>Writes demo content into the data folder so captures show a populated UI.</summary>
    public static void SeedDemoData()
    {
        var state = Services.AppState.Instance;
        if (state.Articles.Count > 0) return;
        // a fake key so the masked-input + character counter are visible in captures
        state.Settings.ApiKey = "sk-demo-0123456789abcdefghijklmn";
        var now = DateTime.Now;
        var samples = new[]
        {
            ("国务院关于印发《新一代人工智能发展规划》的通知", "国家政策", "中国政府网", "gov-cn", 5,
                "规划提出到2027年人工智能核心产业规模超过3000亿元，重点部署算力基础设施、行业大模型与数据要素供给。",
                new[] { "到2027年核心产业规模超3000亿元", "建设国家级算力枢纽节点", "推动公共数据分类分级开放" }, "产业政策"),
            ("国家发展改革委关于下达2026年中央预算内投资计划的通知", "部委发布", "国家发展改革委", "ndrc", 4,
                "本批投资重点支持新型基础设施、城市更新与县域公共服务补短板，要求各地在30日内完成项目分解。",
                new[] { "重点支持新型基础设施与城市更新", "30日内完成项目分解下达", "按月调度开工率与资金支付" }, "财政金融"),
            ("安徽省人民政府办公厅印发关于促进数据要素市场化配置改革实施方案", "地方政务", "安徽省人民政府", "ah-gov", 5,
                "方案围绕公共数据授权运营、数据交易机构建设与数据产业园区培育三方面提出18条举措。",
                new[] { "开展公共数据授权运营试点", "建设省级数据交易机构", "培育数据产业集聚区" }, "科技创新"),
            ("安徽省发展改革委关于组织申报2026年新能源产业发展专项资金的通知", "地方政务", "安徽省发展和改革委", "ah-fzggw", 4,
                "支持光伏、储能、氢能等方向产业化项目，单个项目最高补助2000万元，申报截止时间为本月底。",
                new[] { "单个项目最高补助2000万元", "覆盖光伏、储能、氢能", "本月底截止申报" }, "能源双碳"),
            ("国务院办公厅关于进一步优化营商环境的意见", "国家政策", "中国政府网", "gov-cn", 4,
                "意见提出持续降低制度性交易成本，深化涉企审批改革，推广“一件事一次办”。",
                new[] { "降低制度性交易成本", "推广一件事一次办", "清理隐性准入壁垒" }, "地方动态"),
            ("国家发展改革委新闻发布会：上半年固定资产投资同比增长5.2%", "部委发布", "国家发展改革委", "ndrc", 3,
                "基础设施投资增长较快，制造业投资保持韧性，民间投资增速由负转正。",
                new[] { "固定资产投资同比增长5.2%", "制造业投资保持韧性", "民间投资增速转正" }, "财政金融"),
        };

        foreach (var s in samples)
        {
            var a = new Models.Article
            {
                Id = Guid.NewGuid().ToString("N"),
                Title = s.Item1,
                Url = "https://example.gov.cn/demo/" + Guid.NewGuid().ToString("N")[..8] + ".htm",
                SiteId = s.Item4,
                SiteName = s.Item3,
                SourceCategory = s.Item2,
                Category = s.Item8,
                PublishedAt = now.AddDays(-Random.Shared.Next(0, 3)).Date.AddHours(9),
                FetchedAt = now.AddMinutes(-Random.Shared.Next(5, 400)),
                Content = s.Item6 + "\n" + string.Join("", Enumerable.Range(1, 4)
                    .Select(i => $"\n第{i}段正文：围绕重点任务，各地各部门要结合实际抓好落实，确保政策落地见效。")),
                Summary = s.Item6,
                KeyPoints = s.Item7.ToList(),
                Tags = new List<string> { s.Item8, s.Item2 },
                KeywordsHit = new List<string> { "政策", "规划" },
                Relevance = s.Item5,
                AnalysisState = Models.AnalysisState.Done,
                AnalyzedAt = now.AddMinutes(-30),
                AnalysisModel = "deepseek-chat",
                IsRead = false
            };
            state.Articles.Insert(0, a);
        }

        // a couple of queue states so the analysis page is not empty in captures
        var pendingSeeds = new[]
        {
            ("安徽省发展改革委关于组织申报2026年度社会领域中央预算内投资项目的通知", "地方政务", "安徽省发展和改革委", "ah-fzggw",
                "围绕教育、医疗、养老、托育等领域组织项目申报，要求各地于本月底前完成入库。"),
            ("国家发展改革委关于完善价格治理机制的指导意见", "部委发布", "国家发展改革委", "ndrc",
                "意见围绕重要民生商品、公共服务价格机制提出改革方向，强调更好发挥市场作用。"),
        };
        foreach (var p in pendingSeeds)
        {
            state.Articles.Insert(0, new Models.Article
            {
                Title = p.Item1,
                Url = "https://example.gov.cn/demo/" + Guid.NewGuid().ToString("N")[..8] + ".htm",
                SiteId = p.Item4,
                SiteName = p.Item3,
                SourceCategory = p.Item2,
                PublishedAt = now.Date.AddHours(10),
                FetchedAt = now.AddMinutes(-Random.Shared.Next(10, 90)),
                Content = p.Item5,
                KeywordsHit = new List<string> { "投资", "政策" },
                Relevance = 4,
                AnalysisState = Models.AnalysisState.Pending
            });
        }

        foreach (var site in state.Sources)
        {
            site.LastRunAt = now.AddHours(-2).ToString("yyyy-MM-dd HH:mm");
            site.LastStatus = site.Id == "ah-fzggw" ? "新增 3 条" : "无新条目";
            site.LastCount = site.Id == "ah-fzggw" ? 3 : 0;
        }

        state.Digests.Insert(0, new Models.DigestRecord
        {
            Date = now.ToString("yyyy-MM-dd"),
            Markdown = "# 今日要点\n\n- 人工智能与数据要素成为政策主线，国家与省级层面同步加码。\n- 安徽在新能源与数据交易两条线上给出真金白银的支持。\n\n## 国家政策\n\n**国务院印发新一代人工智能发展规划** — 到2027年核心产业规模超3000亿元，算力与数据供给是抓手。\n\n## 地方政务\n\n**安徽数据要素市场化配置改革实施方案** — 18条举措，公共数据授权运营是突破口。\n\n> 趋势观察：政策重心正从“建平台”转向“给场景、给数据、给订单”。",
            ArticleCount = 6,
            Model = "deepseek-chat"
        });
        state.SaveAllNow();
    }
}
