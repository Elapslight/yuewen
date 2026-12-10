using System.Text;
using Yuewei.Services;

namespace Yuewei;

/// <summary>Debug helper: `Yuewei.exe --dump page.html [selector]` writes dump.txt next to the exe
/// with the extracted title/body so parser tuning does not need a debugger.</summary>
public static class HtmlDebug
{
    public static void Dump(string[] args)
    {
        var i = Array.FindIndex(args, a => a.Equals("--dump", StringComparison.OrdinalIgnoreCase));
        if (i < 0 || i + 1 >= args.Length) return;
        var file = args[i + 1];
        var selector = i + 2 < args.Length && !args[i + 2].StartsWith("--", StringComparison.Ordinal) ? args[i + 2] : null;
        if (!File.Exists(file)) return;

        var html = File.ReadAllText(file);
        var meta = Html.ExtractMetadata(html);
        var title = Html.DetectTitle(html);
        var raw = Html.ExtractMainText(html, selector);
        var body = Html.CleanArticleBody(raw, title);
        var pageDate = Html.ParseDateFromPage(html);

        var sb = new StringBuilder();
        sb.AppendLine("file     : " + Path.GetFileName(file));
        sb.AppendLine("selector : " + (selector ?? "(auto)"));
        sb.AppendLine("title    : " + title);
        sb.AppendLine("metaTitle: " + meta.Title);
        sb.AppendLine("metaDate : " + meta.PubDate?.ToString("yyyy-MM-dd") + "   pageDate: " + pageDate?.ToString("yyyy-MM-dd"));
        sb.AppendLine("source   : " + meta.Source + "  column: " + meta.Column);
        sb.AppendLine($"raw      : {raw.Length} chars, {Html.CountCjk(raw)} cjk");
        sb.AppendLine($"body     : {body.Length} chars, {Html.CountCjk(body)} cjk");
        sb.AppendLine();
        sb.AppendLine("--- head ---");
        sb.AppendLine(body.Length > 500 ? body[..500] : body);
        sb.AppendLine();
        sb.AppendLine("--- tail ---");
        sb.AppendLine(body.Length > 500 ? body[^500..] : "");
        sb.AppendLine();

        // blocks that would be candidates, for tuning
        sb.AppendLine("--- element candidates (top 12 by cjk) ---");
        foreach (var c in Html.DescribeBlocks(html).Take(12))
            sb.AppendLine(c);

        foreach (var junk in new[] { "网站地图", "京ICP备", "主办单位", "打印本页", "字号" })
        {
            var pos = body.IndexOf(junk, StringComparison.Ordinal);
            sb.AppendLine($"contains {junk}: {pos >= 0}" + (pos >= 0 ? $"  pos={pos}" : ""));
        }

        File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "dump.txt"), sb.ToString(), Encoding.UTF8);
    }
}
