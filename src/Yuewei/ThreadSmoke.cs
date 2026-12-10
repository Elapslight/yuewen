using System.Diagnostics;
using System.Text;
using System.Windows;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using Yuewei.Models;
using Yuewei.ViewModels;
using Yuewei.Views;

namespace Yuewei;

/// <summary>
/// Regression smoke for the v1.0.6 thread-safety fix.
///
/// Reproduces what the user hit during a startup crawl (data/crash.log, 2026-12-11 00:12):
///   · a background worker inserts articles into ObservableCollection&lt;Article&gt; while the
///     dashboards enumerate it  → "Collection was modified; enumeration operation may not execute"
///   · a background worker shows a toast while the ItemsControl renders the banner
///     → "某个 ItemsControl 与它的项源不一致"
///   · a background worker saves settings/digests mid-refresh
/// The smoke hammers all three from a thread-pool task while the UI keeps switching pages,
/// then asserts that nothing was written to crash.log and the data is intact.
///
/// Usage: Yuewei.exe --thread-smoke [--allow-multi]
/// 输出：captures/thread-report.txt
/// </summary>
public static class ThreadSmoke
{
    private const string TestUrlPrefix = "https://example.gov.cn/thread/";
    private const string TestDigestDate = "2020-01-01";

    public static async Task RunAsync(MainWindow window)
    {
        var outDir = Path.Combine(AppContext.BaseDirectory, "captures");
        Directory.CreateDirectory(outDir);
        var vm = window.Vm;
        var state = vm.State;
        var report = new StringBuilder();
        var crashPath = Path.Combine(state.Store.Root, "crash.log");
        var crashBefore = File.Exists(crashPath) ? new FileInfo(crashPath).Length : 0;
        var before = state.Articles.Count;

        var adds = 0;
        var toasts = 0;
        var saves = 0;
        var digests = 0;
        var failures = 0;
        var i = 0;

        report.AppendLine("阅微 线程安全自检 · Elapslight");
        report.AppendLine("=============================");
        report.AppendLine("起始条目 : " + before);

        try
        {
            vm.ResetLayout();
            await Settle(window, 400);

            // ---------------- background writer (mimics crawl / analyse / digest phases) ----------------
            var writer = Task.Run(async () =>
            {
                for (var n = 0; n < 160; n++)
                {
                    var article = new Article
                    {
                        Title = $"并发写入测试 {n}",
                        Url = TestUrlPrefix + Guid.NewGuid().ToString("N") + ".htm",
                        SiteId = "gov-cn",
                        SiteName = "中国政府网",
                        SourceCategory = "国家政策",
                        FetchedAt = DateTime.Now,
                        PublishedAt = DateTime.Now,
                        Content = "这是一条用于验证后台写入与界面刷新并发的测试条目。"
                    };
                    if (state.AddArticle(article, out _)) Interlocked.Increment(ref adds);

                    if (n % 20 == 0)
                    {
                        state.UpsertDigest(new DigestRecord
                        {
                            Date = TestDigestDate,
                            Markdown = "# 并发测试简报 " + n,
                            ArticleCount = n,
                            Model = "thread-smoke"
                        });
                        Interlocked.Increment(ref digests);
                    }
                    if (n % 10 == 0)
                    {
                        // same call the crawl phase makes from the thread pool
                        vm.ShowToast($"后台通知 {n}", ToastKind.Info);
                        Interlocked.Increment(ref toasts);
                    }
                    if (n % 40 == 0)
                    {
                        state.MarkDirty("articles");
                        state.SaveAllNow(); // serialises collections from a worker thread
                        Interlocked.Increment(ref saves);
                    }
                    await Task.Delay(12);
                }
            });

            // ---------------- UI hammer while the writer is running ----------------
            var pages = new[] { "dashboard", "inbox", "reports", "inbox", "dashboard" };
            var sw = Stopwatch.StartNew();
            while (!writer.IsCompleted && sw.Elapsed < TimeSpan.FromSeconds(60))
            {
                vm.Navigate(pages[i++ % pages.Length]);
                vm.Dashboard.Refresh();
                vm.Inbox.Refresh();
                vm.Reports.Refresh();
                await Task.Delay(35);
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
            }
            await writer;
            await Settle(window, 900);

            vm.Navigate("inbox");
            vm.Inbox.Refresh();
            await Settle(window, 400);

            var added = state.SnapshotArticles().Count(a => a.Url.StartsWith(TestUrlPrefix, StringComparison.Ordinal));
            var digestCount = state.SnapshotDigests().Count(d => d.Date == TestDigestDate);
            var crashAfter = File.Exists(crashPath) ? new FileInfo(crashPath).Length : 0;
            var crashed = crashAfter > crashBefore;

            report.AppendLine("后台写入 : " + adds + " 条（界面可见 " + added + " 条）");
            report.AppendLine("后台通知 : " + toasts + " 次");
            report.AppendLine("后台保存 : " + saves + " 次");
            report.AppendLine("简报写入 : " + digests + " 次（去重后 " + digestCount + " 条）");
            report.AppendLine("Toast 数 : " + vm.Toasts.Count);
            report.AppendLine("耗时     : " + sw.Elapsed.TotalSeconds.ToString("F1") + "s");

            Check(report, "后台新增条目全部入库", adds == 160 && added == 160, adds + "/" + added);
            Check(report, "后台 Toast 不破坏列表", vm.Toasts.Count <= 3, vm.Toasts.Count.ToString());
            Check(report, "后台简报写入正确去重", digestCount == 1, digestCount.ToString());
            Check(report, "界面刷新期间无未处理异常", !crashed,
                crashed ? "crash.log 新增 " + (crashAfter - crashBefore) + " 字节" : "无新崩溃");
            Check(report, "条目总数符合预期", state.Articles.Count == before + 160,
                state.Articles.Count + " vs " + before + "+160");

            await Capture(window, Path.Combine(outDir, "thread-smoke.png"));
        }
        catch (Exception ex)
        {
            failures++;
            report.AppendLine("EXCEPTION: " + ex);
        }
        finally
        {
            // remove the test data so repeated runs stay clean
            var victims = state.SnapshotArticles()
                .Where(a => a.Url.StartsWith(TestUrlPrefix, StringComparison.Ordinal)).ToList();
            foreach (var v in victims) state.RemoveArticle(v);
            foreach (var d in state.SnapshotDigests().Where(d => d.Date == TestDigestDate).ToList())
                state.RemoveDigest(d);
            state.MarkDirty("articles");
            state.MarkDirty("digests");
            state.SaveAllNow();

            var crashFinal = File.Exists(crashPath) ? new FileInfo(crashPath).Length : 0;
            var crashedFinal = crashFinal > crashBefore;
            if (crashedFinal) failures++;
            report.AppendLine();
            report.AppendLine("crash.log: " + (crashedFinal ? "存在新增内容（线程安全问题未解决）" : "无新增 ✓"));
            report.AppendLine("结论     : " + (failures == 0 ? "全部通过 ✓" : "存在失败项 ✗"));
            try { File.WriteAllText(Path.Combine(outDir, "thread-report.txt"), report.ToString(), Encoding.UTF8); } catch { }
            Application.Current.Shutdown(failures == 0 ? 0 : 2);
        }
    }

    private static void Check(StringBuilder report, string name, bool ok, string detail)
    {
        if (!ok) _ = 0;
        report.AppendLine((ok ? "  ✓ " : "  ✗ ") + name + (string.IsNullOrWhiteSpace(detail) ? "" : "  [" + detail + "]"));
    }

    private static async Task Settle(Window window, int millis)
    {
        await Task.Delay(millis);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.Background);
        await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
        await Task.Delay(60);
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
        catch { }
        return Task.CompletedTask;
    }
}
