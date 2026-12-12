using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Yuewei.Services;

/// <summary>
/// Flow-document helpers for the Word-like annotation layer on a crawled article.
///
/// The original crawled text stays untouched in <see cref="Models.Article.Content"/>;
/// only the user's own formatting (highlight / colour / bold / edits) is serialised to
/// FlowDocument XAML and stored in <see cref="Models.Article.AnnotationXaml"/>.
/// Kept free of UI controls so the round-trip can be verified headlessly by self-test.
/// </summary>
public static class RichTextService
{
    public const double DefaultFontSize = 13.5;
    public const double MinFontSize = 10;
    public const double MaxFontSize = 32;

    private static readonly FontFamily UiFont =
        new("Microsoft YaHei UI, Microsoft YaHei, Segoe UI");

    /// <summary>Clamp a stored/picked body size to a sane reading range.</summary>
    public static double EffectiveFontSize(double fontSize) =>
        Math.Clamp(fontSize <= 0 ? DefaultFontSize : fontSize, MinFontSize, MaxFontSize);

    public static FlowDocument BuildDocument(string? xaml, string? plainText, double fontSize = DefaultFontSize)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = UiFont,
            FontSize = EffectiveFontSize(fontSize),
            LineHeight = 24
        };
        if (!string.IsNullOrWhiteSpace(xaml) && TryLoad(doc, xaml)) return doc;
        FillPlain(doc, plainText);
        return doc;
    }

    /// <summary>Document for the AI result block (摘要 + 关键要点) so the user can highlight /
    /// colour / bold / resize it just like the body. Prefers the saved annotation XAML; falls
    /// back to rebuilding from the current AI fields (which are never modified).</summary>
    public static FlowDocument BuildAnalysisDocument(string? xaml, string? summary,
        IReadOnlyList<string>? points, double fontSize = DefaultFontSize)
    {
        var doc = new FlowDocument
        {
            PagePadding = new Thickness(0),
            FontFamily = UiFont,
            FontSize = EffectiveFontSize(fontSize),
            LineHeight = 24
        };
        if (!string.IsNullOrWhiteSpace(xaml) && TryLoad(doc, xaml)) return doc;

        doc.Blocks.Clear();
        if (!string.IsNullOrWhiteSpace(summary))
        {
            doc.Blocks.Add(new Paragraph(new Run(summary.Trim()))
            {
                Margin = new Thickness(0, 0, 0, 10)
            });
        }
        if (points is { Count: > 0 })
        {
            doc.Blocks.Add(new Paragraph(new Run("关键要点"))
            {
                Margin = new Thickness(0, 0, 0, 4),
                FontWeight = FontWeights.SemiBold,
                FontSize = 12.5
            });
            var index = 1;
            foreach (var point in points)
            {
                if (string.IsNullOrWhiteSpace(point)) continue;
                doc.Blocks.Add(new Paragraph(new Run($"{index++}. {point.Trim()}"))
                {
                    Margin = new Thickness(0, 1, 0, 1)
                });
            }
        }
        return doc;
    }

    public static void FillPlain(FlowDocument doc, string? plainText)
    {
        doc.Blocks.Clear();
        var text = (plainText ?? "").Replace("\r\n", "\n").Replace('\r', '\n');
        if (string.IsNullOrWhiteSpace(text))
            text = "（这条信息没有抓取到正文，可在正文区域直接粘贴补充。）";
        foreach (var line in text.Split('\n'))
        {
            var paragraph = new Paragraph(new Run(line)) { Margin = new Thickness(0, 0, 0, 8) };
            doc.Blocks.Add(paragraph);
        }
    }

    public static string ToXaml(FlowDocument doc)
    {
        var range = new TextRange(doc.ContentStart, doc.ContentEnd);
        using var stream = new MemoryStream();
        range.Save(stream, DataFormats.Xaml);
        return Encoding.UTF8.GetString(stream.ToArray());
    }

    private static bool TryLoad(FlowDocument doc, string xaml)
    {
        try
        {
            var range = new TextRange(doc.ContentStart, doc.ContentEnd);
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(xaml));
            range.Load(stream, DataFormats.Xaml);
            return true;
        }
        catch
        {
            return false;
        }
    }

    public static bool HasAnnotation(string? xaml) => !string.IsNullOrWhiteSpace(xaml);

    /// <summary>Plain text of a document (used by “提取选中” and for tests).</summary>
    public static string GetText(FlowDocument doc) =>
        new TextRange(doc.ContentStart, doc.ContentEnd).Text;
}
