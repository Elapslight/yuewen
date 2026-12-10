using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace Yuewei.Services;

/// <summary>Tiny Markdown renderer for the digest preview. Covers what the digest
/// prompt actually emits: headings, bold, bullets, quotes, rules and paragraphs.
/// WPF FlowDocument gives crisp Chinese typography and selectable text.</summary>
public static class MarkdownText
{
    public static string Plain(string md)
    {
        if (string.IsNullOrEmpty(md)) return "";
        var s = Regex.Replace(md, @"^#{1,6}\s+", "", RegexOptions.Multiline);
        s = s.Replace("**", "").Replace("`", "");
        s = Regex.Replace(s, @"^>\s?", "", RegexOptions.Multiline);
        s = Regex.Replace(s, @"^\s*[-*+]\s+", "· ", RegexOptions.Multiline);
        return s.Trim();
    }

    public static FlowDocument ToDocument(string md, bool dark)
    {
        var textBrush = new SolidColorBrush(dark ? Color.FromRgb(0xEC, 0xF1, 0xFA) : Color.FromRgb(0x18, 0x20, 0x2E));
        var mutedBrush = new SolidColorBrush(dark ? Color.FromRgb(0xA6, 0xB2, 0xC8) : Color.FromRgb(0x5B, 0x67, 0x79));
        var accentBrush = new SolidColorBrush(dark ? Color.FromRgb(0x5B, 0x8C, 0xFF) : Color.FromRgb(0x2F, 0x6F, 0xEB));
        var borderBrush = new SolidColorBrush(dark ? Color.FromRgb(0x33, 0x41, 0x5C) : Color.FromRgb(0xD2, 0xDA, 0xE8));
        var quoteBg = new SolidColorBrush(dark ? Color.FromRgb(0x18, 0x20, 0x2F) : Color.FromRgb(0xF8, 0xFA, 0xFD));
        var codeBg = new SolidColorBrush(dark ? Color.FromRgb(0x0F, 0x16, 0x24) : Color.FromRgb(0xF1, 0xF4, 0xFA));

        var doc = new FlowDocument
        {
            FontFamily = new FontFamily("Microsoft YaHei UI, Microsoft YaHei, Segoe UI"),
            FontSize = 13.5,
            Foreground = textBrush,
            PagePadding = new Thickness(0),
            LineHeight = 24,
            TextAlignment = TextAlignment.Left
        };

        if (string.IsNullOrWhiteSpace(md)) return doc;

        var lines = md.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n');
        var para = new List<string>();

        void FlushParagraph()
        {
            if (para.Count == 0) return;
            var p = NewParagraph(textBrush);
            AddInline(p, string.Join(" ", para).Trim(), textBrush, accentBrush, codeBg);
            doc.Blocks.Add(p);
            para.Clear();
        }

        for (var i = 0; i < lines.Length; i++)
        {
            var raw = lines[i];
            var line = raw.TrimEnd();

            if (line.Trim().Length == 0) { FlushParagraph(); continue; }

            // horizontal rule
            if (Regex.IsMatch(line, @"^\s*([-*_])\1{2,}\s*$"))
            {
                FlushParagraph();
                doc.Blocks.Add(new BlockUIContainer(new System.Windows.Controls.Border
                {
                    Height = 1,
                    Background = borderBrush,
                    Margin = new Thickness(0, 10, 0, 12)
                }));
                continue;
            }

            // heading
            var h = Regex.Match(line, @"^(#{1,6})\s+(.*)$");
            if (h.Success)
            {
                FlushParagraph();
                var level = h.Groups[1].Value.Length;
                var hp = NewParagraph(textBrush);
                hp.FontSize = level == 1 ? 19 : level == 2 ? 16 : 14.5;
                hp.FontWeight = FontWeights.SemiBold;
                hp.Margin = new Thickness(0, level <= 2 ? 16 : 12, 0, 7);
                AddInline(hp, h.Groups[2].Value, textBrush, accentBrush, codeBg);
                doc.Blocks.Add(hp);
                continue;
            }

            // quote
            var quote = Regex.Match(line, @"^\s*>\s?(.*)$");
            if (quote.Success)
            {
                FlushParagraph();
                var qp = NewParagraph(mutedBrush);
                qp.Margin = new Thickness(0, 4, 0, 10);
                var border = new System.Windows.Controls.Border
                {
                    BorderBrush = accentBrush,
                    BorderThickness = new Thickness(3, 0, 0, 0),
                    Background = quoteBg,
                    Padding = new Thickness(12, 9, 10, 9),
                    Margin = new Thickness(0, 0, 0, 10),
                    CornerRadius = new CornerRadius(0, 8, 8, 0)
                };
                var qdoc = new FlowDocument(NewParagraph(mutedBrush, quote.Groups[1].Value));
                qdoc.PagePadding = new Thickness(0);
                qdoc.FontFamily = doc.FontFamily;
                qdoc.FontSize = 13;
                border.Child = new System.Windows.Controls.RichTextBox(qdoc)
                {
                    BorderThickness = new Thickness(0),
                    Background = Brushes.Transparent,
                    IsReadOnly = true,
                    Padding = new Thickness(0),
                    Margin = new Thickness(0),
                    IsDocumentEnabled = true
                };
                doc.Blocks.Add(new BlockUIContainer(border));
                continue;
            }

            // bullet / numbered list
            var bullet = Regex.Match(line, @"^\s*[-*+]\s+(.*)$");
            var numbered = Regex.Match(line, @"^\s*(\d+)[.、)]\s+(.*)$");
            if (bullet.Success || numbered.Success)
            {
                FlushParagraph();
                var content = bullet.Success ? bullet.Groups[1].Value : numbered.Groups[2].Value;
                var marker = bullet.Success ? "•" : numbered.Groups[1].Value + ".";
                var lp = NewParagraph(textBrush);
                lp.Margin = new Thickness(16, 2, 0, 2);
                lp.TextIndent = -12;
                var markerRun = new Run(marker + "  ")
                {
                    Foreground = accentBrush,
                    FontWeight = FontWeights.SemiBold
                };
                lp.Inlines.Add(markerRun);
                AddInline(lp, content, textBrush, accentBrush, codeBg);
                doc.Blocks.Add(lp);
                continue;
            }

            para.Add(line.Trim());
        }
        FlushParagraph();
        return doc;
    }

    private static Paragraph NewParagraph(Brush fg, string? text = null)
    {
        var p = new Paragraph { Margin = new Thickness(0, 0, 0, 8), Foreground = fg, LineHeight = 24 };
        if (text != null) p.Inlines.Add(new Run(text));
        return p;
    }

    /// <summary>Handles **bold**, `code` and plain runs inside a paragraph.</summary>
    private static void AddInline(Paragraph p, string text, Brush fg, Brush accent, Brush codeBg)
    {
        var rx = new Regex(@"(\*\*(?<b>.+?)\*\*)|(`(?<c>[^`]+)`)");
        var pos = 0;
        foreach (Match m in rx.Matches(text))
        {
            if (m.Index > pos) p.Inlines.Add(new Run(text[pos..m.Index]) { Foreground = fg });
            if (m.Groups["b"].Success)
            {
                p.Inlines.Add(new Bold(new Run(m.Groups["b"].Value)) { Foreground = fg });
            }
            else if (m.Groups["c"].Success)
            {
                p.Inlines.Add(new Run(m.Groups["c"].Value)
                {
                    FontFamily = new FontFamily("Cascadia Mono, Consolas, Microsoft YaHei UI"),
                    Background = codeBg,
                    Foreground = fg,
                    FontSize = 12.5
                });
            }
            pos = m.Index + m.Length;
        }
        if (pos < text.Length) p.Inlines.Add(new Run(text[pos..]) { Foreground = fg });
    }
}
