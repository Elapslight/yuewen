using System.Text.RegularExpressions;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei;

/// <summary>
/// Headless verification for everything that can be checked without a network or
/// an AI key: encoding sniffing, link extraction, body extraction, scoring,
/// persistence round-trips, prompt/JSON handling and Markdown rendering.
/// Run with:  Yuewei.exe --selftest
/// </summary>
public static class SelfTest
{
    private static int _passed;
    private static int _failed;
    private static readonly StringBuilder Report = new();

    public static bool RunAll(out string report)
    {
        _passed = 0;
        _failed = 0;
        Report.Clear();
        Report.AppendLine("阅微 自检 · Elapslight");
        Report.AppendLine("========================");

        Section("HTML / 编码");
        TestEncoding();
        TestEntitiesAndText();
        TestLinkExtraction();
        TestMainTextExtraction();
        TestDateParsing();

        Section("评分与过滤");
        TestScoring();
        TestNormalization();

        Section("数据模型与持久化");
        TestSerialization();
        TestCsvFree();

        Section("模块化布局");
        TestLayoutSettings();

        Section("富文本标注");
        TestRichText();

        Section("定时补跑与简报兜底");
        TestSchedulerAndDigest();

        Section("AI 接口协议");
        TestPromptAndParse();
        TestJsonExtraction();

        Section("Markdown 渲染");
        TestMarkdown();

        Section("调度时间");
        TestTimeParsing();

        Section("AI 配置校验与时间排序");
        TestAiConfiguration();
        TestAiDiagnostics();
        TestSorting();

        Section("真实页面解析（离线基准）");
        TestRealPages();
        TestCrawlDatePrefilter();

        Report.AppendLine();
        Report.AppendLine($"结果：{_passed} 通过，{_failed} 失败");
        report = Report.ToString();
        return _failed == 0;
    }

    private static string? FindFixtures()
    {
        var env = Environment.GetEnvironmentVariable("YUEWEI_FIXTURES");
        if (!string.IsNullOrWhiteSpace(env) && Directory.Exists(env)) return env;
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        for (var i = 0; i < 6 && dir != null; i++)
        {
            var candidate = Path.Combine(dir.FullName, "fixtures");
            if (Directory.Exists(candidate)) return candidate;
            dir = dir.Parent;
        }
        return null;
    }

    /// <summary>Runs the real parser against pages captured from the four live sites.</summary>
    private static void TestAiConfiguration()
    {
        static AiService Ai(AppSettings st) => new(st);

        var empty = new AppSettings { BaseUrl = "", Model = "deepseek-chat" };
        Check("未填地址视为未配置", !Ai(empty).IsConfigured && Ai(empty).ConfigurationProblem!.Contains("接口地址"));

        var badUrl = new AppSettings { BaseUrl = "not-a-url", Model = "m", ApiKey = "k" };
        Check("非法地址视为未配置", !Ai(badUrl).IsConfigured && Ai(badUrl).ConfigurationProblem!.Contains("http"));

        var noModel = new AppSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "", ApiKey = "k" };
        Check("未填模型视为未配置", !Ai(noModel).IsConfigured && Ai(noModel).ConfigurationProblem!.Contains("模型"));

        var noKey = new AppSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat", ApiKey = "" };
        Check("远程接口缺 Key 视为未配置",
            !Ai(noKey).IsConfigured && Ai(noKey).ConfigurationProblem!.Contains("API Key"));

        var ready = new AppSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "deepseek-chat", ApiKey = "sk-x" };
        Check("地址+模型+Key 视为已配置", Ai(ready).IsConfigured && Ai(ready).ConfigurationProblem == null);

        var ollama = new AppSettings { BaseUrl = "http://127.0.0.1:11434/v1", Model = "qwen2.5:7b", ApiKey = "" };
        Check("本地接口允许空 Key", Ai(ollama).IsConfigured);

        var missingKeyCall = Ai(noKey);
        var ex = (Exception?)null;
        try { missingKeyCall.ChatAsync("s", "u", 10, 0).GetAwaiter().GetResult(); }
        catch (Exception e) { ex = e; }
        Check("未配置时调用直接给出可读错误",
            ex is AiException && ex.Message.Contains("API Key"), ex?.Message ?? "未抛异常");

        var lastRun = new AppSettings { LastRunDate = "2026-12-10", LastRunAt = "2026-12-10 08:05" };
        var json = System.Text.Json.JsonSerializer.Serialize(lastRun);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json)!;
        Check("上次运行日期可持久化", back.LastRunDate == "2026-12-10" && back.LastRunAt.EndsWith("08:05"));
    }

    private static void TestAiDiagnostics()
    {
        // local / LAN endpoints must not demand a key (Ollama, LM Studio, 内网网关)
        foreach (var url in new[] { "http://127.0.0.1:11434/v1", "http://192.168.1.9:8000/v1",
                                    "http://10.1.2.3/v1", "http://localhost:8080/v1" })
        {
            var ai = new AiService(new AppSettings { BaseUrl = url, Model = "m", ApiKey = "" });
            Check("本地接口免 Key：" + url, ai.IsConfigured, ai.ConfigurationProblem ?? "ok");
        }
        var publicNoKey = new AiService(new AppSettings { BaseUrl = "https://api.deepseek.com/v1", Model = "m", ApiKey = "" });
        Check("公网接口必须填 Key", !publicNoKey.IsConfigured && publicNoKey.ConfigurationProblem!.Contains("API Key"));

        // masked key keeps the length visible for the UI hint
        var key = "sk-1234567890abcdef";
        var masked = AiDiagnostics.MaskKey(key);
        Check("Key 掩码保留长度", masked.Length == key.Length && masked.Contains('*'),
            masked + " len=" + masked.Length);

        // provider error mapping should be actionable
        Check("401 提示 Key 无效", AiService.ExplainHttpError(401, "{}").Contains("API Key"));
        Check("404 提示缺 /v1", AiService.ExplainHttpError(404, "{}").Contains("/v1"));
        Check("429 提示限流", AiService.ExplainHttpError(429, "{}").Contains("限流"));
        Check("服务商错误信息透出",
            AiService.ExplainHttpError(401, "{\"error\":{\"message\":\"Invalid API key\"}}").Contains("Invalid API key"));

        // content can be a string or an array of text parts (newer providers)
        using (var d1 = System.Text.Json.JsonDocument.Parse("{\"content\":\"纯文本\"}"))
            Check("解析字符串 content", AiService.ExtractMessageText(d1.RootElement) == "纯文本");
        using (var d2 = System.Text.Json.JsonDocument.Parse(
                   "{\"content\":[{\"type\":\"text\",\"text\":\"数组\"},{\"type\":\"text\",\"text\":\"内容\"}]}"))
            Check("解析数组 content", AiService.ExtractMessageText(d2.RootElement) == "数组内容");

        var refused = AiService.DescribeNetworkError(new System.Net.Sockets.SocketException(10061));
        Check("连接拒绝提示", refused.Contains("拒绝") || refused.Contains("refused"), refused);
    }

    private static void TestSorting()
    {
        var now = DateTime.Now;
        var a = new Article { Title = "旧闻今天抓到", Url = "https://x/1", PublishedAt = new DateTime(2025, 1, 1), FetchedAt = now };
        var b = new Article { Title = "昨天发布", Url = "https://x/2", PublishedAt = now.AddDays(-1), FetchedAt = now.AddDays(-2) };
        var c = new Article { Title = "无发布日期", Url = "https://x/3", PublishedAt = null, FetchedAt = now.AddDays(-1.5) };

        Check("排序键优先用发布日期", a.EffectiveTime == new DateTime(2025, 1, 1));
        Check("无发布日期回退到抓取时间", c.EffectiveTime == c.FetchedAt && !c.HasPublishTime);

        var ordered = new[] { a, b, c }.OrderByDescending(x => x.EffectiveTime).ToList();
        Check("按显示时间倒序排列", ordered[0].Title == "昨天发布" && ordered[1].Title == "无发布日期" &&
                                     ordered[2].Title == "旧闻今天抓到",
            string.Join(" > ", ordered.Select(x => x.Title)));

        var earliest = new[] { a, b, c }.OrderBy(x => x.EffectiveTime).First();
        Check("最早发布排序", earliest.Title == "旧闻今天抓到");
    }

    private static void TestRealPages()
    {
        var dir = FindFixtures();
        if (dir == null)
        {
            Report.AppendLine("  · 未找到 fixtures/，跳过（设置 YUEWEI_FIXTURES 可指定目录）");
            return;
        }

        var listCases = new (string file, string pattern, int min)[]
        {
            ("gov.cn.html", @"content_\d+\.htm", 25),
            ("gov.cn-zhengce.html", @"content_\d+\.htm", 15),
            ("ndrc-list1.html", @"t\d{8}_\d+\.html", 20),
            ("ndrc-list2.html", @"t\d{8}_\d+\.html", 20),
            ("ah.gov-list1.html", @"ah\.gov\.cn/(?:zwyw|zwgk|public|content)/[^""'\s<>]+\.html", 10),
            ("fzggw.ah-list1.html", @"fzggw\.ah\.gov\.cn/(?:ywdt|public|gzcy)/[^""'\s<>]+\.html", 12),
        };
        foreach (var (file, pattern, min) in listCases)
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path)) { Report.AppendLine($"  · 缺少 {file}，跳过"); continue; }
            var html = File.ReadAllText(path);
            var rx = new Regex(pattern, RegexOptions.IgnoreCase);
            var count = 0;
            string sample = "";
            foreach (var link in Html.ExtractLinks(html))
            {
                var abs = Html.NormalizeUrl(link.Href, new Uri("https://www.gov.cn/"));
                if (string.IsNullOrWhiteSpace(abs)) continue;
                if (!rx.IsMatch(abs)) continue;
                count++;
                if (sample.Length == 0) sample = link.Text;
            }
            Check($"列表页 {file} 解析出 ≥{min} 条", count >= min, $"{count} 条，例如「{Trim(sample, 26)}」");
        }

        var articleCases = new (string file, string selector, string keyword, int minCjk)[]
        {
            ("gov.cn-article.html", "pages_content", "新华社", 2000),
            ("ndrc-article.html", "article_con", "虚拟电厂", 200),
            ("ah.gov-article.html", "wzcon", "安全生产", 500),
            ("fzggw.ah-article.html", "ls-article-info", "机制电价", 600),
        };
        foreach (var (file, selector, keyword, minCjk) in articleCases)
        {
            var path = Path.Combine(dir, file);
            if (!File.Exists(path)) { Report.AppendLine($"  · 缺少 {file}，跳过"); continue; }
            var html = File.ReadAllText(path);
            var meta = Html.ExtractMetadata(html);
            var title = Html.DetectTitle(html);
            var raw = Html.ExtractMainText(html, selector);
            var text = Html.CleanArticleBody(raw, title);
            var cjk = Html.CountCjk(text);
            var date = meta.PubDate ?? Html.ParseDate(text.Length > 400 ? text[..400] : text);
            Check($"{file} 标题", title.Length > 6, Trim(title, 26));
            Check($"{file} 发布日期", date != null, date?.ToString("yyyy-MM-dd") ?? "未识别");
            Check($"{file} 正文长度 ≥{minCjk} 汉字", cjk >= minCjk, $"{cjk} 汉字");
            Check($"{file} 正文含关键内容「{keyword}」", text.Contains(keyword), Trim(text, 30));
            Check($"{file} 正文不含页面导航",
                !text.Contains("网站地图") && !text.Contains("京ICP备") && !text.Contains("主办单位"),
                Trim(text, 30));
        }
    }

    private static string Trim(string s, int n)
    {
        s = (s ?? "").Replace("\n", " ").Replace("  ", " ");
        return s.Length <= n ? s : s[..n] + "…";
    }

    private static void Section(string name)
    {
        Report.AppendLine();
        Report.AppendLine("【" + name + "】");
    }

    private static void Check(string name, bool ok, string detail = "")
    {
        if (ok) { _passed++; Report.AppendLine($"  ✓ {name}" + (detail.Length > 0 ? $"  ({detail})" : "")); }
        else { _failed++; Report.AppendLine($"  ✗ {name}" + (detail.Length > 0 ? $"  → {detail}" : "")); }
    }

    private static bool Eq(string a, string b) => string.Equals(a?.Trim(), b?.Trim(), StringComparison.Ordinal);

    private static void TestEncoding()
    {
        var gbkHtml = "<html><head><meta charset=\"gb2312\"></head><body>国家发展和改革委员会</body></html>";
        var gbkBytes = Encoding.GetEncoding("GB18030").GetBytes(gbkHtml);
        var decoded = Html.Decode(gbkBytes, "text/html");
        Check("GB2312/GBK 页面解码", decoded.Contains("国家发展和改革委员会"), decoded.Length + " chars");

        var utf8Html = "<html><head><meta charset=\"utf-8\"></head><body>安徽省人民政府</body></html>";
        var utf8Bytes = new UTF8Encoding(false).GetBytes(utf8Html);
        Check("UTF-8 页面解码", Html.Decode(utf8Bytes, "text/html; charset=utf-8").Contains("安徽省人民政府"));

        var noMeta = new UTF8Encoding(false).GetBytes("<html><body>数据要素×行动计划</body></html>");
        Check("无声明时 UTF-8 探测", Html.Decode(noMeta, "text/html").Contains("数据要素"));
    }

    private static void TestEntitiesAndText()
    {
        var html = "<div><p>第一段&nbsp;内容&amp;符号</p><script>var a=1;</script><p>第二段</p></div>";
        var text = Html.StripTags(html);
        Check("HTML 转纯文本", text.Contains("第一段 内容&符号") && text.Contains("第二段") && !text.Contains("var a"),
            text.Replace("\n", "⏎"));
        Check("实体解码", Html.DecodeEntities("&lt;政策&gt; &quot;十四五&quot;") == "<政策> \"十四五\"");
    }

    private static void TestLinkExtraction()
    {
        var html = """
            <html><body>
            <div class="list">
              <li><a href="/zhengce/202501/t20250101_123.htm" title="关于促进数据产业发展的意见">关于促进数据产业发展的意见</a><span>2025-01-01</span></li>
              <li><a href='https://www.ndrc.gov.cn/xxgk/zcfb/tz/202501/t20250102_456.html'>国家发展改革委关于印发规划的通知</a><span>2025-01-02</span></li>
              <li><a href="javascript:void(0)">不该出现</a></li>
              <li><a href="/index.htm">更多</a></li>
            </div>
            </body></html>
            """;
        var links = Html.ExtractLinks(html);
        Check("链接数量", links.Count == 2, "得到 " + links.Count);
        var first = links.FirstOrDefault(l => l.Href.Contains("t20250101_123"));
        Check("相对链接解析", first != null && Html.NormalizeUrl(first.Href, new Uri("https://www.gov.cn/"))
            == "https://www.gov.cn/zhengce/202501/t20250101_123.htm");
        Check("上下文日期", first != null && Html.ParseDate(first.Context) == new DateTime(2025, 1, 1));
        Check("标题文本", first != null && first.Text == "关于促进数据产业发展的意见");
        Check("过滤 javascript 链接", links.All(l => !l.Href.StartsWith("javascript")));
    }

    private static void TestMainTextExtraction()
    {
        var body = string.Join("", Enumerable.Range(1, 6).Select(i =>
            $"<p>这是第{i}段正文内容，涉及产业规划、重大项目与资金安排，需要完整保留。</p>"));
        var html = $"""
            <html><body>
              <div class="nav"><a href="/">首页</a><a href="/a">新闻</a></div>
              <div id="zoom">{body}</div>
              <div class="footer">版权所有</div>
            </body></html>
            """;
        var text = Html.ExtractMainText(html);
        Check("正文块提取", text.Contains("这是第6段正文内容"), text.Length + " chars");
        Check("未混入导航", !text.Contains("版权所有"));

        var cjk = Html.CountCjk("产业政策与数据要素");
        Check("中文计数", cjk == 9, cjk.ToString());
    }

    private static void TestDateParsing()
    {
        Check("中文日期", Html.ParseDate("2025年3月7日") == new DateTime(2025, 3, 7));
        Check("短横线日期", Html.ParseDate("发布时间：2024-12-01 10:30") == new DateTime(2024, 12, 1));
        Check("URL 日期", Html.ParseDate("https://x.gov.cn/t20250307_1.html") == new DateTime(2025, 3, 7));
        Check("非法日期", Html.ParseDate("2024-13-40") == null);
    }

    private static void TestScoring()
    {
        var keywords = new List<Keyword>
        {
            new() { Text = "规划", Group = "规划", Weight = 2 },
            new() { Text = "人工智能", Group = "产业", Weight = 3, Aliases = "AI|大模型" },
            new() { Text = "能源", Group = "能源", Weight = 2 },
        };
        var scoring = new ScoringService(keywords);

        var (s1, m1) = scoring.Score("安徽省人工智能产业发展规划发布", "本规划提出做大 AI 产业，建设大模型平台。");
        Check("标题强命中得分高", s1 >= 4, "score=" + s1 + " hits=" + string.Join(",", m1.Select(m => m.Keyword)));
        Check("别名命中", m1.Any(m => m.Keyword == "人工智能"));

        var (s2, _) = scoring.Score("关于加强安全生产工作的通知", "各有关单位要压实责任，做好隐患排查。");
        Check("无关内容低分", s2 <= 2, "score=" + s2);

        var (s3, _) = scoring.Score("关于能源保供的紧急通知", "做好迎峰度冬能源保供工作。");
        Check("标题命中能源", s3 >= 3, "score=" + s3);
    }

    private static void TestNormalization()
    {
        var a = Html.CanonicalKey("https://www.gov.cn/zhengce/2025/a.htm?utm=1#top");
        var b = Html.CanonicalKey("https://www.gov.cn/zhengce/2025/a.htm");
        Check("URL 归一化去重", a == b, a);
        Check("标题归一化", CrawlService.NormalizeTitle("关于 印发《规划》的通知！") ==
                            CrawlService.NormalizeTitle("关于印发规划的通知"));
    }

    private static void TestLayoutSettings()
    {
        var s = new AppSettings();
        Check("布局默认值：左栏 58% / 28% / 50%",
            Math.Abs(s.InboxSplit - 0.58) < 1e-9 && Math.Abs(s.ReportsSplit - 0.28) < 1e-9 &&
            Math.Abs(s.StudioSplit - 0.50) < 1e-9,
            $"{s.InboxSplit:F2}/{s.ReportsSplit:F2}/{s.StudioSplit:F2}");
        Check("布局默认：回到概览、普通模式", s.LastModule == "dashboard" && !s.FocusMode);

        s.InboxSplit = 0.95;
        s.ReportsSplit = 0.01;
        s.StudioSplit = 0.90;
        Check("分栏比例被夹紧到安全区间",
            Math.Abs(s.InboxSplit - 0.80) < 1e-9 && Math.Abs(s.ReportsSplit - 0.18) < 1e-9 &&
            Math.Abs(s.StudioSplit - 0.75) < 1e-9,
            $"inbox={s.InboxSplit:F2} reports={s.ReportsSplit:F2} studio={s.StudioSplit:F2}");

        s.InboxSplit = 0.62;
        var notified = false;
        s.PropertyChanged += (_, e) => notified |= e.PropertyName == nameof(AppSettings.InboxSplit);
        s.InboxSplit = 0.64;
        Check("分栏比例变更会通知界面", notified);

        s.LastModule = "inbox";
        s.FocusMode = true;
        var json = System.Text.Json.JsonSerializer.Serialize(s);
        var back = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(json,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Check("设置序列化保留布局偏好",
            back != null && Math.Abs(back.InboxSplit - 0.64) < 1e-9 && back.LastModule == "inbox" && back.FocusMode);

        var defaults = new AppSettings();
        Check("自动分析默认开启", defaults.AutoAnalyzeNew);
        Check("关闭窗口默认收回到托盘", defaults.CloseToTray);

        // ---- v1.5.0: AI 结果 / 正文 可调占比 + 上下或左右 ----
        Check("详情分栏默认 32% 上下排列",
            Math.Abs(defaults.DetailSplit - 0.32) < 1e-9 && !defaults.DetailSideBySide,
            $"{defaults.DetailSplit:F2} sideBySide={defaults.DetailSideBySide}");

        defaults.DetailSplit = 0.99;
        Check("详情分栏比例被夹紧到 0.85", Math.Abs(defaults.DetailSplit - 0.85) < 1e-9,
            defaults.DetailSplit.ToString("F2"));
        defaults.DetailSplit = 0.01;
        Check("详情分栏比例被夹紧到 0.15", Math.Abs(defaults.DetailSplit - 0.15) < 1e-9,
            defaults.DetailSplit.ToString("F2"));
        defaults.DetailSplit = 0.45;
        defaults.DetailSideBySide = true;
        var detailJson = System.Text.Json.JsonSerializer.Serialize(defaults);
        var detailBack = System.Text.Json.JsonSerializer.Deserialize<AppSettings>(detailJson,
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true });
        Check("设置序列化保留详情排版偏好",
            detailBack != null && Math.Abs(detailBack.DetailSplit - 0.45) < 1e-9 && detailBack.DetailSideBySide);

        var orientationConverter = new SideBySideToOrientationConverter();
        var horizontal = orientationConverter.Convert(true, typeof(object), null!, System.Globalization.CultureInfo.CurrentCulture);
        var vertical = orientationConverter.Convert(false, typeof(object), null!, System.Globalization.CultureInfo.CurrentCulture);
        Check("并排开关映射为分栏方向",
            horizontal is System.Windows.Controls.Orientation.Horizontal &&
            vertical is System.Windows.Controls.Orientation.Vertical,
            $"{horizontal}/{vertical}");
    }

    private static void TestRichText()
    {
        var doc = RichTextService.BuildDocument(null, "第一行正文\n第二行正文");
        Check("纯文本构建富文本文档", RichTextService.GetText(doc).Contains("第二行正文"));

        var range = new TextRange(doc.ContentStart, doc.ContentEnd);
        range.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        range.ApplyPropertyValue(TextElement.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0xFF, 0xE9, 0x6E)));
        var xaml = RichTextService.ToXaml(doc);
        Check("标注可序列化为 XAML", xaml.Length > 50 && xaml.Contains("Bold"), xaml.Length + " 字符");

        var loaded = RichTextService.BuildDocument(xaml, "");
        var loadedRange = new TextRange(loaded.ContentStart, loaded.ContentEnd);
        Check("重新载入后加粗保留",
            loadedRange.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight w && w == FontWeights.Bold);
        Check("重新载入后高亮保留",
            loadedRange.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush bg &&
            bg.Color == Color.FromRgb(0xFF, 0xE9, 0x6E),
            (loadedRange.GetPropertyValue(TextElement.BackgroundProperty) as SolidColorBrush)?.Color.ToString() ?? "null");

        var lost = RichTextService.BuildDocument("<不是合法的文档", "兜底正文");
        Check("损坏的 XAML 回退到纯文本", RichTextService.GetText(lost).Contains("兜底正文"));
        Check("空正文有占位提示",
            RichTextService.GetText(RichTextService.BuildDocument(null, "")).Contains("没有抓取到正文"));

        // ---- body font size (v1.1.1) ----
        Check("默认正文字号 13.5", Math.Abs(RichTextService.BuildDocument(null, "字号").FontSize - 13.5) < 1e-9);
        Check("正文可指定字号", Math.Abs(RichTextService.BuildDocument(null, "字号", 18).FontSize - 18) < 1e-9);
        Check("字号超出范围会夹紧",
            Math.Abs(RichTextService.BuildDocument(null, "字号", 99).FontSize - RichTextService.MaxFontSize) < 1e-9 &&
            Math.Abs(RichTextService.BuildDocument(null, "字号", 1).FontSize - RichTextService.MinFontSize) < 1e-9);
        Check("字号 0 视为默认值", Math.Abs(RichTextService.EffectiveFontSize(0) - 13.5) < 1e-9);

        var sizedDoc = RichTextService.BuildDocument(null, "局部字号测试", 15);
        var sizedRange = new TextRange(sizedDoc.ContentStart, sizedDoc.ContentEnd);
        sizedRange.ApplyPropertyValue(TextElement.FontSizeProperty, 21.0);
        var sizedXaml = RichTextService.ToXaml(sizedDoc);
        var sizedBack = RichTextService.BuildDocument(sizedXaml, "", 15);
        var sizedBackRange = new TextRange(sizedBack.ContentStart, sizedBack.ContentEnd);
        var backSize = sizedBackRange.GetPropertyValue(TextElement.FontSizeProperty);
        Check("局部字号随注解 XAML 往返",
            backSize is double back && Math.Abs(back - 21) < 0.01, backSize?.ToString() ?? "null");
        Check("文章字号字段默认 0", Math.Abs(new Article().AnnotationFontSize) < 1e-9);

        // ---- v1.3.0: 简报正文可标注（Markdown 文档必须能序列化为 XAML） ----
        var digestMd = "# 今日简报\n\n> 共 3 条\n\n**重点** 内容\n\n- 项目一\n- 项目二\n\n---\n\n正文段落。";
        var digestDoc = MarkdownText.ToDocument(digestMd, false);
        var digestRange = new TextRange(digestDoc.ContentStart, digestDoc.ContentEnd);
        digestRange.ApplyPropertyValue(TextElement.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0xFF, 0xE9, 0x6E)));
        digestRange.ApplyPropertyValue(TextElement.FontWeightProperty, FontWeights.Bold);
        var digestXaml = RichTextService.ToXaml(digestDoc);
        Check("简报文档可序列化为标注 XAML", digestXaml.Length > 500, digestXaml.Length + " 字符");
        Check("简报文档不含 UI 容器（标注可往返）",
            !digestXaml.Contains("BlockUIContainer", StringComparison.Ordinal) &&
            !digestXaml.Contains("RichTextBox", StringComparison.Ordinal));
        var digestBack = RichTextService.BuildDocument(digestXaml, "");
        var digestBackRange = new TextRange(digestBack.ContentStart, digestBack.ContentEnd);
        Check("简报标注可还原",
            digestBackRange.GetPropertyValue(TextElement.FontWeightProperty) is FontWeight digestWeight &&
            digestWeight == FontWeights.Bold &&
            digestBackRange.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush digestBg &&
            digestBg.Color == Color.FromRgb(0xFF, 0xE9, 0x6E));
        Check("DigestRecord 默认无标注",
            new DigestRecord().AnnotationXaml == "" && Math.Abs(new DigestRecord().AnnotationFontSize) < 1e-9);

        // ---- v1.4.0: AI 分析结果（摘要 + 要点）可标注 ----
        var analysisDoc = RichTextService.BuildAnalysisDocument(null,
            "这是一段 AI 摘要。", new[] { "要点一", "要点二" });
        var analysisText = RichTextService.GetText(analysisDoc);
        Check("AI 结果文档包含摘要与要点",
            analysisText.Contains("这是一段 AI 摘要") && analysisText.Contains("要点一") && analysisText.Contains("要点二"));
        var analysisRange = new TextRange(analysisDoc.ContentStart, analysisDoc.ContentEnd);
        analysisRange.ApplyPropertyValue(TextElement.BackgroundProperty,
            new SolidColorBrush(Color.FromRgb(0xFF, 0xE9, 0x6E)));
        var analysisXaml = RichTextService.ToXaml(analysisDoc);
        var analysisBack = RichTextService.BuildAnalysisDocument(analysisXaml, "忽略", Array.Empty<string>());
        var analysisBackRange = new TextRange(analysisBack.ContentStart, analysisBack.ContentEnd);
        Check("AI 结果标注可往返",
            analysisBackRange.GetPropertyValue(TextElement.BackgroundProperty) is SolidColorBrush analysisBg &&
            analysisBg.Color == Color.FromRgb(0xFF, 0xE9, 0x6E) &&
            RichTextService.GetText(analysisBack).Contains("要点二"));
        Check("Article 默认无 AI 结果标注",
            new Article().AnalysisXaml == "" && Math.Abs(new Article().AnalysisFontSize) < 1e-9);
        var starred = new DigestRecord();
        starred.IsStarred = true;
        Check("简报可收藏且图标随状态变化",
            starred.IsStarred && starred.StarGlyph == "\uE735" && new DigestRecord().StarGlyph == "\uE734");
    }

    /// <summary>v1.2.0: the list-page date pre-filter only helps when list text really carries
    /// publish dates; verify against the saved real list pages.</summary>
    private static void TestCrawlDatePrefilter()
    {
        var fixtures = FindFixtures();
        if (fixtures == null)
        {
            Check("缺少 fixtures 目录，日期预筛无法验证", false);
            return;
        }
        var listFile = Path.Combine(fixtures, "gov.cn-zhengce.html");
        if (!File.Exists(listFile)) listFile = Path.Combine(fixtures, "gov.cn-list1.html");
        if (!File.Exists(listFile))
        {
            Check("列表页 fixture 存在", false);
            return;
        }

        var html = File.ReadAllText(listFile);
        var baseUri = new Uri("https://www.gov.cn/");
        int total = 0, dated = 0;
        foreach (var link in Html.ExtractLinks(html))
        {
            var abs = Html.NormalizeUrl(link.Href, baseUri);
            if (string.IsNullOrWhiteSpace(abs) || !abs.Contains("/zhengce/", StringComparison.Ordinal)) continue;
            total++;
            if (Html.ParseDate(link.Context) != null) dated++;
        }
        Check("列表页候选能解析发布日期（日期预筛可用）", total > 0 && dated > 0,
            $"{dated}/{total} 条带日期");

        var firstDate = Html.ExtractLinks(html)
            .Select(l => Html.ParseDate(l.Context))
            .FirstOrDefault(d => d != null);
        if (firstDate is { } fd)
        {
            var window = new CrawlWindow(DateTime.Today.AddDays(-6), DateTime.Today);
            Check("日期窗口能正确判定列表页日期",
                window.Contains(fd) == (fd.Date >= window.From && fd.Date <= window.To),
                fd.ToString("yyyy-MM-dd"));
        }
    }

    private static void TestSchedulerAndDigest()
    {
        var today = new DateTime(2026, 12, 12);
        var yesterday = "2026-12-11";

        // v1.1.2 regression: the scheduler used to seed "ran today" at construction, which
        // silently disabled both the launch catch-up and the 8:00 tick.
        Check("关机错过 8 点后启动应补跑",
            SchedulerService.IsDue(today.AddHours(9), "08:00", yesterday, "", out _, out _, out _));
        Check("8 点之前不补跑",
            !SchedulerService.IsDue(today.AddHours(7), "08:00", yesterday, "", out _, out _, out _));
        Check("当天已跑过则不重复",
            !SchedulerService.IsDue(today.AddHours(9), "08:00", "2026-12-12", "", out _, out _, out _));
        Check("本次会话已跑过则不重复",
            !SchedulerService.IsDue(today.AddHours(9), "08:00", yesterday, "2026-12-12", out _, out _, out _));
        Check("时间格式异常时按 08:00 判定",
            SchedulerService.IsDue(today.AddHours(9), "not-a-time", yesterday, "", out var due, out _, out _) &&
            due.Hour == 8);

        var articles = new List<Article>
        {
            new()
            {
                Title = "今天发布的已分析",
                SourceCategory = "国家政策",
                Summary = "提出培育数据产业集聚区。",
                PublishedAt = new DateTime(2026, 12, 12, 9, 0, 0),
                FetchedAt = new DateTime(2026, 12, 12, 10, 0, 0),
                Relevance = 5,
                AnalysisState = AnalysisState.Done
            },
            new()
            {
                Title = "今天发布的待分析",
                SourceCategory = "地方政务",
                Summary = "单个项目最高补助2000万元。",
                PublishedAt = new DateTime(2026, 12, 12, 11, 0, 0),
                FetchedAt = new DateTime(2026, 12, 12, 12, 0, 0),
                Relevance = 4,
                AnalysisState = AnalysisState.Pending
            },
            new()
            {
                Title = "昨天发布的已分析",
                SourceCategory = "部委发布",
                Summary = "昨天发布的历史政策。",
                PublishedAt = new DateTime(2026, 12, 11, 9, 0, 0),
                FetchedAt = new DateTime(2026, 12, 12, 8, 0, 0),
                Relevance = 5,
                AnalysisState = AnalysisState.Done
            }
        };

        // v1.2.0: 每日简报只汇总「当天发布」的信息，而不是今天抓取的所有信息
        var picked = RunCoordinator.DigestCandidates(articles, new DateTime(2026, 12, 12));
        Check("简报只汇总当天发布的信息",
            picked.Count == 1 && picked[0].Title == "今天发布的已分析",
            string.Join(" / ", picked.Select(a => a.Title)));
        Check("今天未分析时退回当天发布条目",
            RunCoordinator.DigestCandidates(
                articles.Where(a => a.AnalysisState != AnalysisState.Done), new DateTime(2026, 12, 12))
                .All(a => a.PublishedAt!.Value.Date == new DateTime(2026, 12, 12)));
        Check("其它日期发布的不进当天简报",
            RunCoordinator.DigestCandidates(articles, new DateTime(2026, 12, 10)).Count == 0);

        // v1.2.0: 20:00 每日简报定时
        Check("20 点之前不生成简报",
            !SchedulerService.IsDigestDue(today.AddHours(19), "20:00", yesterday, "", out _));
        Check("20 点之后应生成简报",
            SchedulerService.IsDigestDue(today.AddHours(20).AddMinutes(1), "20:00", yesterday, "", out _));
        Check("当天已生成简报则不重复",
            !SchedulerService.IsDigestDue(today.AddHours(21), "20:00", "2026-12-12", "", out _));
        Check("简报时间格式异常时按 20:00 判定",
            SchedulerService.IsDigestDue(today.AddHours(21), "abc", yesterday, "", out var digestDue) &&
            digestDue.Hour == 20);

        // v1.2.0: 抓取内容发布日期窗口
        var todayWindow = CrawlWindow.FromSettings(new AppSettings { CrawlDateMode = "today" }, today);
        Check("抓取日期窗口：今天发布",
            todayWindow.Contains(today) && !todayWindow.Contains(today.AddDays(-1)) && todayWindow.Contains(today.AddDays(-1).AddHours(23)) == false);
        var weekWindow = CrawlWindow.FromSettings(new AppSettings { CrawlDateMode = "last7" }, today);
        Check("抓取日期窗口：最近 7 天",
            weekWindow.Contains(today.AddDays(-6)) && !weekWindow.Contains(today.AddDays(-7)));
        var customWindow = CrawlWindow.FromSettings(new AppSettings
        {
            CrawlDateMode = "custom",
            CrawlDateFrom = "2026-12-01",
            CrawlDateTo = "2026-12-10"
        }, today);
        Check("抓取日期窗口：自定义时间段",
            customWindow.Contains(new DateTime(2026, 12, 5)) && !customWindow.Contains(new DateTime(2026, 12, 11)));
        var reversedWindow = CrawlWindow.FromSettings(new AppSettings
        {
            CrawlDateMode = "custom",
            CrawlDateFrom = "2026-12-10",
            CrawlDateTo = "2026-12-01"
        }, today);
        Check("抓取日期窗口：起止颠倒自动纠正", reversedWindow.Contains(new DateTime(2026, 12, 5)));
        Check("抓取日期窗口：非法自定义回退为不限",
            !CrawlWindow.FromSettings(new AppSettings { CrawlDateMode = "custom", CrawlDateFrom = "abc" }, today).IsBounded);
        Check("抓取日期窗口：提示文案",
            todayWindow.Describe().Contains("当天发布") && new CrawlWindow(null, null).Describe() == "全部日期");

        var md = RunCoordinator.BuildLocalDigest("2026-12-12", articles.Take(1).ToList(), aiAttempted: false);
        Check("本地汇总简报包含标题与要点", md.Contains("# 2026-12-12 每日简报") && md.Contains("## 今日要点"),
            md.Length + " 字符");
        Check("本地汇总简报注明当天发布与来源", md.Contains("当天发布") && md.Contains("### 国家政策"));
        Check("本地汇总简报不臆造内容", md.Contains("未做推断"));
    }

    private static void TestSerialization()
    {
        var article = new Article
        {
            Title = "测试标题",
            Url = "https://www.gov.cn/a.htm",
            SiteName = "中国政府网",
            SourceCategory = "国家政策",
            PublishedAt = new DateTime(2025, 2, 3),
            Summary = "摘要",
            KeyPoints = new List<string> { "要点一", "要点二" },
            Tags = new List<string> { "产业", "安徽" },
            KeywordsHit = new List<string> { "产业" },
            Relevance = 4,
            AnalysisState = AnalysisState.Done,
            AnalysisModel = "deepseek-chat"
        };
        var json = System.Text.Json.JsonSerializer.Serialize(article);
        var back = System.Text.Json.JsonSerializer.Deserialize<Article>(json, new System.Text.Json.JsonSerializerOptions
        {
            PropertyNameCaseInsensitive = true
        });
        Check("Article 序列化往返", back != null && back.Title == article.Title &&
                                     back.KeyPoints.Count == 2 && back.AnalysisState == AnalysisState.Done &&
                                     back.PublishedAt == article.PublishedAt);

        var tmp = Path.Combine(Path.GetTempPath(), "yuewei-selftest-" + Guid.NewGuid().ToString("N")[..6]);
        try
        {
            var store = new DataStore(tmp);
            store.Save(store.SettingsFile, new AppSettings { Model = "test-model" });
            var loaded = store.Load(store.SettingsFile, () => new AppSettings());
            Check("设置读写往返", loaded.Model == "test-model");
            store.Save(store.ArticlesFile, new List<Article> { article });
            var list = store.Load(store.ArticlesFile, () => new List<Article>());
            Check("信息列表读写往返", list.Count == 1 && list[0].Title == "测试标题");
        }
        finally
        {
            try { Directory.Delete(tmp, true); } catch { }
        }
    }

    private static void TestCsvFree()
    {
        // scanning/export helpers exist and stay deterministic
        var md = "# 标题\n\n- 一\n- 二\n\n> 引用";
        var plain = MarkdownText.Plain(md);
        Check("Markdown 转纯文本", plain.Contains("标题") && plain.Contains("· 一") && plain.Contains("引用"),
            plain.Replace("\n", "⏎"));
    }

    private static void TestPromptAndParse()
    {
        var json = """
            {"relevance": 5, "summary": "这是概括。", "key_points": ["要点A", "要点B"], "tags": ["产业", "安徽"], "category": "产业政策"}
            """;
        var result = AiService.ParseAnalysis(json);
        Check("分析 JSON 解析", result.Relevance == 5 && result.Summary == "这是概括。" &&
                                 result.KeyPoints.Count == 2 && result.Tags.Count == 2 &&
                                 result.Category == "产业政策");

        var fenced = "```json\n" + json + "\n```";
        var result2 = AiService.ParseAnalysis(fenced);
        Check("代码块包裹解析", result2.Relevance == 5 && result2.KeyPoints.Count == 2);

        var prose = "这是一段没有 JSON 的回复，模型直接说了结论。";
        var result3 = AiService.ParseAnalysis(prose);
        Check("非 JSON 兜底", result3.Summary.Contains("没有 JSON") && result3.Relevance == 3);

        var light = AiService.DepthProfile(ThinkingDepth.Light);
        var deep = AiService.DepthProfile(ThinkingDepth.Deep);
        Check("推理深度档位", light.maxTokens < deep.maxTokens && deep.guide.Contains("逐层拆解"));
    }

    private static void TestJsonExtraction()
    {
        Check("提取 JSON 对象", AiService.ExtractJson("前缀 {\"a\":1} 后缀") == "{\"a\":1}");
        Check("提取嵌套 JSON", AiService.ExtractJson("```\n{\"a\":{\"b\":2}}\n```").Contains("\"b\":2"));
    }

    private static void TestMarkdown()
    {
        var doc = MarkdownText.ToDocument("# 标题\n\n**重点** 内容\n\n- 项目一\n- 项目二\n\n> 引述", false);
        Check("Markdown 生成文档", doc.Blocks.Count >= 4, doc.Blocks.Count + " blocks");
    }

    private static void TestTimeParsing()
    {
        Check("时间解析 08:00", SchedulerService.TryParseTime("08:00", out var h1, out var m1) && h1 == 8 && m1 == 0);
        Check("时间解析 23:59", SchedulerService.TryParseTime("23:59", out var h2, out var m2) && h2 == 23 && m2 == 59);
        Check("非法时间", !SchedulerService.TryParseTime("25:99", out _, out _));
    }
}
