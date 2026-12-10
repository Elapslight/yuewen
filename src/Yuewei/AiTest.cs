using System.Text;
using Yuewei.Models;
using Yuewei.Services;

namespace Yuewei;

/// <summary>Headless AI connectivity check used by the packaged build's diagnostics:
/// <c>Yuewei.exe --aitest &lt;baseUrl&gt; &lt;model&gt; [apiKey]</c>.
/// Prints the endpoint outcome (status, latency, provider message) and writes ai-test-report.txt.</summary>
public static class AiTest
{
    public static int Run(string[] args)
    {
        EncodingSetup.Init();
        var i = Array.FindIndex(args, a => a.Equals("--aitest", StringComparison.OrdinalIgnoreCase));
        if (i < 0) return 2;
        var positional = args.Skip(i + 1).Where(a => !a.StartsWith("--", StringComparison.Ordinal)).ToList();
        var baseUrl = positional.ElementAtOrDefault(0) ?? "";
        var model = positional.ElementAtOrDefault(1) ?? "";
        var apiKey = positional.ElementAtOrDefault(2) ?? "";

        var settings = new AppSettings { BaseUrl = baseUrl, Model = model, ApiKey = apiKey };
        var ai = new AiService(settings);
        var report = new StringBuilder();
        report.AppendLine("阅微 · AI 接口连通性测试");
        report.AppendLine("BaseUrl : " + baseUrl);
        report.AppendLine("Model   : " + model);
        report.AppendLine("Key     : " + AiDiagnostics.MaskKey(apiKey) + $" (len={apiKey.Length})");
        var problem = ai.ConfigurationProblem;
        report.AppendLine("配置检查 : " + (problem ?? "通过"));

        var code = 2;
        if (problem == null)
        {
            try
            {
                var sw = System.Diagnostics.Stopwatch.StartNew();
                var text = ai.ChatAsync("你是连通性测试助手。", "只回复两个字：可用", 32, 0)
                    .GetAwaiter().GetResult();
                sw.Stop();
                report.AppendLine($"结果     : 成功 · {ai.LastStatus} · 回复「{text.Trim()}」");
                code = 0;
            }
            catch (Exception ex)
            {
                report.AppendLine("结果     : 失败 · " + ai.LastStatus);
                report.AppendLine("原因     : " + ex.Message.Replace("\n", "\n           "));
            }
        }

        var path = Path.Combine(AppContext.BaseDirectory, "ai-test-report.txt");
        try { File.WriteAllText(path, report.ToString(), Encoding.UTF8); } catch { }
        try
        {
            Console.OutputEncoding = Encoding.UTF8;
            Console.WriteLine(report.ToString());
            Console.Out.Flush();
        }
        catch { }
        return code;
    }
}
