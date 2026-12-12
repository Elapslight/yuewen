using System.Diagnostics;
using System.Windows;
using System.Text;
using Yuewei.ViewModels;
using Yuewei.Views;

namespace Yuewei;

/// <summary>
/// End-to-end smoke test for the analysis pipeline: points the app at a mock
/// OpenAI-compatible server, queues every pending item, and hammers the UI
/// (page switches + tab switches) while analysis results stream back in.
/// Reproduces the "ItemsControl inconsistent with its items source" scenario and
/// asserts that no crash was logged.
///
/// Usage: Yuewei.exe --analyze-smoke [--allow-multi]
///   env YUEWEI_MOCK_AI   base url, default http://127.0.0.1:18765/v1
///   env YUEWEI_MOCK_MODEL model name, default "ok"
/// </summary>
public static class AnalyzeSmoke
{
    public static async Task RunAsync(MainWindow window)
    {
        var outDir = Path.Combine(AppContext.BaseDirectory, "captures");
        Directory.CreateDirectory(outDir);
        var vm = window.Vm;
        var report = new StringBuilder();
        try
        {
            var baseUrl = Environment.GetEnvironmentVariable("YUEWEI_MOCK_AI") ?? "http://127.0.0.1:18765/v1";
            var model = Environment.GetEnvironmentVariable("YUEWEI_MOCK_MODEL") ?? "ok";

            vm.State.Settings.BaseUrl = baseUrl;
            vm.State.Settings.Model = model;
            vm.State.Settings.ApiKey = "smoke-test-key";
            vm.State.Settings.FilterEnabled = false;
            vm.State.Settings.FilterPreScreenWithAI = false;
            vm.State.Settings.DailyAiBudget = 200;
            vm.State.Settings.AnalysisConcurrency = 2;
            vm.Ai.Reset();
            vm.State.SaveAllNow();

            // re-analyse *every* article so results stream in while the UI is being hammered
            foreach (var a in vm.State.Articles)
            {
                a.AnalysisState = Models.AnalysisState.Pending;
                a.AnalysisError = "";
            }
            var pending = vm.State.Articles.Count;
            report.AppendLine("mock    : " + baseUrl + "  model=" + model);
            report.AppendLine("pending : " + pending);

            vm.Analysis.AnalyzeAll();

            // stress the UI while results arrive: page switches + tab switches
            var sw = Stopwatch.StartNew();
            var pages = new[] { "analysis", "inbox", "dashboard" };
            var tick = 0;
            while (sw.Elapsed < TimeSpan.FromSeconds(45))
            {
                if (vm.Queue.QueueDepth == 0 && !vm.Queue.IsRunning) break;
                vm.Navigate(pages[tick % pages.Length]);
                tick++;
                await Task.Delay(130);
                vm.Analysis.SelectTab(vm.Analysis.Tabs[1]);
                await Task.Delay(110);
                vm.Analysis.SelectTab(vm.Analysis.Tabs[0]);
                await Task.Delay(110);
            }
            report.AppendLine("elapsed : " + sw.Elapsed.TotalSeconds.ToString("F1") + "s");
            await Task.Delay(700);

            var done = vm.State.Articles.Count(a => a.AnalysisState == Models.AnalysisState.Done);
            var failed = vm.State.Articles.Count(a => a.AnalysisState == Models.AnalysisState.Failed);
            report.AppendLine("done    : " + done);
            report.AppendLine("failed  : " + failed);
            var firstFailed = vm.State.Articles.FirstOrDefault(a => a.AnalysisState == Models.AnalysisState.Failed);
            if (firstFailed != null) report.AppendLine("failure : " + firstFailed.Title + " → " + firstFailed.AnalysisError);

            // v1.1.2: a reasoning-only model answer must not become the digest text; the runner
            // retries once and then falls back to a local digest instead of failing.
            var digestDay = vm.State.SnapshotArticles().Select(a => a.FetchedAt.Date)
                .DefaultIfEmpty(DateTime.Today).Max();
            vm.State.Settings.Model = "reasoning";
            vm.Ai.Reset();
            var digest = await vm.Runner.GenerateDigestAsync(digestDay);
            report.AppendLine("digest  : " + (digest == null
                ? "null（" + vm.Runner.Progress.Message + "）"
                : digest.Model + " / " + digest.ArticleCount + " 条 / " + digest.Markdown.Length + " 字符"));
            report.AppendLine("fallback: " + (digest != null && digest.Model.Contains("本地汇总") ? "已用本地汇总 ✓" : "未触发 ✗"));

            vm.Navigate("analysis");
            await Task.Delay(600);
            Capture(window, Path.Combine(outDir, "analysis-smoke.png"));

            vm.Navigate("inbox");
            await Task.Delay(500);
            Capture(window, Path.Combine(outDir, "inbox-smoke.png"));
        }
        catch (Exception ex)
        {
            report.AppendLine("EXCEPTION: " + ex);
        }
        finally
        {
            var crashPath = Path.Combine(vm.State.Store.Root, "crash.log");
            var crashed = File.Exists(crashPath);
            report.AppendLine("crash.log: " + (crashed ? "存在（界面线程出现过未处理异常）" : "不存在 ✓"));
            if (crashed)
            {
                try { report.AppendLine(File.ReadAllText(crashPath)); } catch { }
            }
            try { File.WriteAllText(Path.Combine(outDir, "smoke-report.txt"), report.ToString(), Encoding.UTF8); } catch { }
            Application.Current.Shutdown(0);
        }
    }

    private static void Capture(Window window, string path)
    {
        try
        {
            var root = (System.Windows.Media.Visual)window.Content;
            var w = (int)Math.Max(1, window.ActualWidth);
            var h = (int)Math.Max(1, window.ActualHeight);
            var bmp = new System.Windows.Media.Imaging.RenderTargetBitmap(w, h, 96, 96,
                System.Windows.Media.PixelFormats.Pbgra32);
            bmp.Render(root);
            var enc = new System.Windows.Media.Imaging.PngBitmapEncoder();
            enc.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bmp));
            using var fs = File.Create(path);
            enc.Save(fs);
        }
        catch { }
    }
}
