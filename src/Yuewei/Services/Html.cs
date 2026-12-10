using System.Net;
using System.Text;
using System.Text.RegularExpressions;

namespace Yuewei.Services;

/// <summary>Native HTML handling: no external parser, so the portable build stays
/// dependency-free. Structure-aware scanning (tag stack + text prefix sums) rather
/// than naive regex, which matters because government portals nest their content
/// divs several levels deep.</summary>
public static class Html
{
    private static readonly Regex ScriptStyleRx = new(
        @"<(script|style|noscript|svg|template|iframe)[^>]*>.*?</\1\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex CommentRx = new(@"<!--.*?-->",
        RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex TagRx = new("<[^>]{1,4000}>", RegexOptions.Compiled);
    private static readonly Regex TagScanRx = new(@"<[^>]{1,4000}>", RegexOptions.Compiled);

    private static readonly Regex SpaceRx = new(@"[ \t\u00A0\u3000\r\f\v]+", RegexOptions.Compiled);
    private static readonly Regex BlankLineRx = new(@"\n{3,}", RegexOptions.Compiled);

    private static readonly Regex AnchorRx = new(
        @"<a\b(?<attrs>[^>]{0,600})>(?<inner>.*?)</a\s*>",
        RegexOptions.IgnoreCase | RegexOptions.Singleline | RegexOptions.Compiled);

    private static readonly Regex HrefRx = new(@"href\s*=\s*[""'](?<u>[^""']+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex TitleAttrRx = new(@"title\s*=\s*[""'](?<t>[^""']+)[""']",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    // ================= encoding =================

    public static Encoding SniffEncoding(byte[] bytes, string? contentTypeCharset)
    {
        if (!string.IsNullOrWhiteSpace(contentTypeCharset))
        {
            var e = MapEncoding(contentTypeCharset);
            if (e != null) return e;
        }

        if (bytes.Length >= 3 && bytes[0] == 0xEF && bytes[1] == 0xBB && bytes[2] == 0xBF) return new UTF8Encoding(false);
        if (bytes.Length >= 2 && bytes[0] == 0xFF && bytes[1] == 0xFE) return Encoding.Unicode;
        if (bytes.Length >= 2 && bytes[0] == 0xFE && bytes[1] == 0xFF) return Encoding.BigEndianUnicode;

        var head = Encoding.ASCII.GetString(bytes, 0, Math.Min(bytes.Length, 4096));
        var m = Regex.Match(head, @"charset\s*=\s*[""']?\s*(?<c>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
        if (m.Success)
        {
            var e = MapEncoding(m.Groups["c"].Value);
            if (e != null) return e;
        }

        try
        {
            new UTF8Encoding(false, true).GetString(bytes);
            return new UTF8Encoding(false);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding("GB18030");
        }
    }

    public static Encoding? MapEncoding(string name)
    {
        if (string.IsNullOrWhiteSpace(name)) return null;
        var n = name.Trim().ToLowerInvariant();
        return n switch
        {
            "utf8" or "utf-8" or "unicode-1-1-utf-8" => new UTF8Encoding(false),
            "gb2312" or "gbk" or "gb18030" or "x-gbk" or "gb_2312-80" or "cp936" => Encoding.GetEncoding("GB18030"),
            "big5" or "big-5" => Encoding.GetEncoding("big5"),
            _ => TryGet(name)
        };

        static Encoding? TryGet(string n)
        {
            try { return Encoding.GetEncoding(n); } catch { return null; }
        }
    }

    public static string Decode(byte[] bytes, string contentType)
    {
        string? cs = null;
        var m = Regex.Match(contentType ?? "", @"charset\s*=\s*(?<c>[A-Za-z0-9_\-]+)", RegexOptions.IgnoreCase);
        if (m.Success) cs = m.Groups["c"].Value;
        var enc = SniffEncoding(bytes, cs);
        return enc.GetString(bytes);
    }

    // ================= text cleanup =================

    public static string StripTags(string html)
    {
        if (string.IsNullOrEmpty(html)) return "";
        var s = ScriptStyleRx.Replace(html, " ");
        s = CommentRx.Replace(s, " ");
        s = Regex.Replace(s, @"<br\s*/?>", "\n", RegexOptions.IgnoreCase);
        s = Regex.Replace(s, @"</(p|div|li|tr|h[1-6]|section)\s*>", "\n", RegexOptions.IgnoreCase);
        s = TagRx.Replace(s, " ");
        s = WebUtility.HtmlDecode(s);
        s = s.Replace("\u200b", "").Replace("\uFEFF", "");
        s = SpaceRx.Replace(s, " ");
        s = Regex.Replace(s, " *\n *", "\n");
        s = BlankLineRx.Replace(s, "\n\n");
        return s.Trim();
    }

    public static string DecodeEntities(string s) => WebUtility.HtmlDecode(s ?? "");

    public static string Clean(string s)
    {
        if (string.IsNullOrEmpty(s)) return "";
        s = WebUtility.HtmlDecode(s);
        s = s.Replace("\u200b", "").Replace("\u00A0", " ").Replace("\u3000", " ");
        s = SpaceRx.Replace(s, " ").Trim();
        return s;
    }

    // ================= links =================

    public sealed class LinkHit
    {
        public string Href { get; set; } = "";
        public string Text { get; set; } = "";
        public string Context { get; set; } = "";
        public int Index { get; set; }
    }

    public static List<LinkHit> ExtractLinks(string html)
    {
        var result = new List<LinkHit>();
        if (string.IsNullOrEmpty(html)) return result;

        foreach (Match m in AnchorRx.Matches(html))
        {
            var attrs = m.Groups["attrs"].Value;
            var href = HrefRx.Match(attrs);
            if (!href.Success) continue;
            var url = href.Groups["u"].Value.Trim();
            if (url.Length == 0 || url.StartsWith("javascript:", StringComparison.OrdinalIgnoreCase) ||
                url.StartsWith("#") || url.StartsWith("mailto:", StringComparison.OrdinalIgnoreCase))
                continue;

            var inner = m.Groups["inner"].Value;
            var text = Clean(StripTags(inner));
            if (text.Length == 0)
            {
                var t = TitleAttrRx.Match(attrs);
                if (t.Success) text = Clean(t.Groups["t"].Value);
            }
            if (text.Length < 4) continue;

            var start = Math.Max(0, m.Index - 160);
            var end = Math.Min(html.Length, m.Index + m.Length + 160);
            var ctx = Clean(StripTags(html.Substring(start, end - start)));
            if (ctx.Length > 220) ctx = ctx[..220];

            result.Add(new LinkHit { Href = url, Text = text, Context = ctx, Index = m.Index });
        }
        return result;
    }

    // ================= metadata =================

    private static readonly Regex MetaRx = new(
        @"<meta\b[^>]*?(?:name|property)\s*=\s*[""'](?<n>[^""']+)[""'][^>]*?content\s*=\s*[""'](?<c>[^""']*)[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex MetaRx2 = new(
        @"<meta\b[^>]*?content\s*=\s*[""'](?<c>[^""']*)[""'][^>]*?(?:name|property)\s*=\s*[""'](?<n>[^""']+)[""'][^>]*>",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    public sealed class PageMeta
    {
        public string Title { get; set; } = "";
        public DateTime? PubDate { get; set; }
        public string Source { get; set; } = "";
        public string Column { get; set; } = "";
        public string Description { get; set; } = "";
    }

    /// <summary>Portals expose <c>&lt;meta name="ArticleTitle|PubDate|ContentSource|ColumnName"&gt;</c>;
    /// using it beats guessing from layout.</summary>
    public static PageMeta ExtractMetadata(string html)
    {
        var meta = new PageMeta();
        if (string.IsNullOrEmpty(html)) return meta;
        var dict = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (Match m in MetaRx.Matches(html))
            dict.TryAdd(m.Groups["n"].Value.Trim(), Clean(m.Groups["c"].Value));
        foreach (Match m in MetaRx2.Matches(html))
            dict.TryAdd(m.Groups["n"].Value.Trim(), Clean(m.Groups["c"].Value));

        string Get(params string[] keys)
        {
            foreach (var k in keys)
                if (dict.TryGetValue(k, out var v) && !string.IsNullOrWhiteSpace(v)) return v;
            return "";
        }

        meta.Title = Get("ArticleTitle", "og:title", "twitter:title");
        meta.Source = Get("ContentSource", "Source", "Author", "author");
        meta.Column = Get("ColumnName", "ColumnType");
        meta.Description = Get("Description", "og:description");
        var pub = Get("PubDate", "pubdate", "PublishDate", "publishtime", "pubtime",
            "firstpublishedtime", "lastmodifiedtime", "releaseDate", "docpubtime",
            "article:published_time", "date");
        meta.PubDate = ParseDate(pub);
        return meta;
    }

    // ================= article body =================

    private static readonly Regex BadContainerRx = new(
        @"nav|menu|footer|header|crumb|bread|sidebar|share|copyright|banner|search|login|topbar|toolbar|related|recommend|hotword|links|friend",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex GoodContainerRx = new(
        @"content|article|zoom|text|detail|main|pages|TRS|con|wzcon|fbhwz|secnr|info|body",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private sealed class Block
    {
        public string Tag = "";
        public string Id = "";
        public string Class = "";
        public int StartTagEnd;
        public int EndTagStart;
        public int TextLen;
        public int Cjk;
        public int Score;
        public bool SelfClosing;
    }

    /// <summary>Best-effort main-text extraction.
    /// 1) explicit per-site selector (id/class fragment),
    /// 2) structure scan scored by text volume + content-ish class names,
    /// 3) paragraph join, 4) whole-page text.</summary>
    public static string ExtractMainText(string html, string? selector = null)
    {
        if (string.IsNullOrWhiteSpace(html)) return "";
        var clean = ScriptStyleRx.Replace(html, " ");
        clean = CommentRx.Replace(clean, " ");
        var blocks = ScanBlocks(clean);
        if (blocks.Count == 0) return TrimJunk(StripTags(clean));

        // ---- 1) explicit selector ----
        if (!string.IsNullOrWhiteSpace(selector))
        {
            var sel = selector!.Trim();
            var hit = blocks
                .Where(b => b.Id.Contains(sel, StringComparison.OrdinalIgnoreCase) ||
                            b.Class.Contains(sel, StringComparison.OrdinalIgnoreCase))
                .OrderByDescending(b => b.TextLen)
                .FirstOrDefault();
            if (hit != null && hit.TextLen >= 80)
            {
                var t = StripTags(clean[hit.StartTagEnd..hit.EndTagStart]);
                if (CountCjk(t) > 40) return TrimJunk(t);
            }
        }

        // ---- 2) scored scan ----
        var scored = new List<Block>();
        foreach (var b in blocks)
        {
            if (b.TextLen < 180) continue;
            var tag = b.Class + " " + b.Id;
            var score = b.Cjk * 2 + b.TextLen / 4;
            if (GoodContainerRx.IsMatch(tag)) score += 350;
            if (BadContainerRx.IsMatch(tag)) score -= b.TextLen * 2;
            if (b.Tag is "html" or "body") score -= 900;
            if (b.Tag is "p" or "span" or "a" or "li" or "td") score -= 250;
            b.Score = score;
            scored.Add(b);
        }

        // Reference = richest block that isn't the whole page; then take the *smallest*
        // block that still holds >=90% of that text, which strips wrapper chrome
        // (breadcrumbs, footers) that a pure "most text" rule would keep.
        var contentish = scored.Where(b => b.Tag is not ("html" or "body")).ToList();
        var best = (contentish.Count > 0 ? contentish : scored)
            .OrderByDescending(b => b.Score).FirstOrDefault();
        if (best != null)
        {
            var referenceCjk = scored.Where(b => b.Tag is not ("html" or "body"))
                .Select(b => b.Cjk).DefaultIfEmpty(best.Cjk).Max();
            var floor = (int)(referenceCjk * 0.9);
            var pick = scored
                .Where(b => b.Cjk >= floor && b.Tag is not ("html" or "body"))
                .Where(b => !BadContainerRx.IsMatch(b.Class + " " + b.Id))
                .OrderBy(b => b.TextLen)
                .FirstOrDefault() ?? best;
            var t = StripTags(clean[pick.StartTagEnd..pick.EndTagStart]);
            if (CountCjk(t) > 60) return TrimJunk(t);
        }

        // ---- 3) paragraph join ----
        var paras = new List<string>();
        foreach (Match m in Regex.Matches(clean, @"<p\b[^>]*>(?<p>.*?)</p\s*>",
                     RegexOptions.IgnoreCase | RegexOptions.Singleline))
        {
            var t = StripTags(m.Groups["p"].Value);
            if (t.Length >= 8 && CountCjk(t) + t.Length / 4 >= 6) paras.Add(t);
        }
        if (paras.Count > 0)
        {
            var joined = string.Join("\n", paras);
            if (CountCjk(joined) > 40) return TrimJunk(joined);
        }

        return TrimJunk(StripTags(clean));
    }

    /// <summary>Diagnostics for parser tuning (used by --dump).</summary>
    public static IEnumerable<string> DescribeBlocks(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) yield break;
        var clean = ScriptStyleRx.Replace(html, " ");
        clean = CommentRx.Replace(clean, " ");
        var blocks = ScanBlocks(clean);
        foreach (var b in blocks.OrderByDescending(b => b.Cjk).Take(20))
            yield return $"cjk={b.Cjk,6} len={b.TextLen,6} <{b.Tag} id='{b.Id}' class='{b.Class}'>";
    }

    private static readonly HashSet<string> NonContentTags = new(StringComparer.OrdinalIgnoreCase)
    {
        "head", "title", "meta", "link", "script", "style", "noscript", "base",
        "br", "img", "input", "hr", "source", "area", "col", "embed", "param", "track", "wbr"
    };

    /// <summary>Single pass over tags; text prefix sums let us measure any element
    /// without re-scanning its subtree.</summary>
    private static List<Block> ScanBlocks(string clean)
    {
        var blocks = new List<Block>(256);
        var stack = new List<(Block block, int textLen, int cjk)>(64);
        var textLen = 0;
        var cjk = 0;
        var pos = 0;

        foreach (Match m in TagScanRx.Matches(clean))
        {
            // text between tags
            if (m.Index > pos)
            {
                var seg = clean.AsSpan(pos, m.Index - pos);
                textLen += seg.Length;
                foreach (var ch in seg)
                    if (ch >= 0x4E00 && ch <= 0x9FFF) cjk++;
            }

            var tagText = m.Value;
            var isClose = tagText.Length > 2 && tagText[1] == '/';
            var nameStart = isClose ? 2 : 1;
            var nameEnd = nameStart;
            while (nameEnd < tagText.Length && (char.IsLetterOrDigit(tagText[nameEnd]) || tagText[nameEnd] == ':' || tagText[nameEnd] == '-'))
                nameEnd++;
            var name = nameEnd > nameStart ? tagText[nameStart..nameEnd].ToLowerInvariant() : "";

            if (isClose)
            {
                for (var i = stack.Count - 1; i >= 0; i--)
                {
                    if (stack[i].block.Tag != name) continue;
                    var b = stack[i].block;
                    b.EndTagStart = m.Index;
                    b.TextLen = textLen - stack[i].textLen;
                    b.Cjk = cjk - stack[i].cjk;
                    if (b.TextLen > 0) blocks.Add(b);
                    stack.RemoveRange(i, stack.Count - i);
                    break;
                }
            }
            else if (name.Length > 0)
            {
                var selfClose = tagText.Length > 2 && tagText[^2] == '/';
                var attrStart = nameEnd;
                var attrEnd = tagText.Length - 1;
                var attrs = attrEnd > attrStart ? tagText[attrStart..attrEnd] : "";
                var b = new Block
                {
                    Tag = name,
                    StartTagEnd = m.Index + m.Length,
                    Id = AttrValue(attrs, "id"),
                    Class = AttrValue(attrs, "class"),
                    SelfClosing = selfClose
                };
                if (selfClose || name is "br" or "img" or "input" or "meta" or "link" or "hr" or "source" or "area" or "base" or "col" or "embed" or "param" or "track" or "wbr")
                    continue;
                if (NonContentTags.Contains(name)) continue;
                stack.Add((b, textLen, cjk));
            }

            pos = m.Index + m.Length;
        }

        // unclosed elements still carry text (malformed portals do this a lot)
        foreach (var (b, tl, cj) in stack)
        {
            b.EndTagStart = clean.Length;
            b.TextLen = textLen - tl;
            b.Cjk = cjk - cj;
            if (b.TextLen > 0) blocks.Add(b);
        }
        return blocks;
    }

    private static string AttrValue(string attrs, string name)
    {
        if (attrs.Length == 0) return "";
        var rx = new Regex(name + @"\s*=\s*[""'](?<v>[^""']*)[""']", RegexOptions.IgnoreCase);
        var m = rx.Match(attrs);
        return m.Success ? Clean(m.Groups["v"].Value) : "";
    }

    private static readonly Regex[] JunkLineRx =
    {
        new(@"^(打印本页|关闭窗口|扫一扫|分享到|分享：|责任编辑|信息来源|来源：|网站地图|返回顶部|上一篇|下一篇|字号|默认|大|超大|阅读：|次|字体)", RegexOptions.Compiled),
        new(@"^\[?\s*(打印|关闭)\s*\]?$", RegexOptions.Compiled),
        new(@"^首页\s*&gt;|^首页\s*>", RegexOptions.Compiled),
        new(@"(京ICP备|网站标识码|主办单位|承办单位|版权所有|政府网站找错|国务院部门网站|地方政府网站)", RegexOptions.Compiled),
        new(@"^(发布时间|发布机构|来源|作者|阅读|字号|字体)[:：]", RegexOptions.Compiled),
    };

    private static string TrimJunk(string text)
    {
        var lines = text.Split('\n')
            .Select(l => l.Trim())
            .Where(l => l.Length > 0)
            .ToList();

        // drop breadcrumb-style head lines and standalone metadata lines
        while (lines.Count > 0 && JunkLineRx.Any(r => r.IsMatch(lines[0])))
            lines.RemoveAt(0);

        var kept = new List<string>(lines.Count);
        foreach (var l in lines)
        {
            if (JunkLineRx.Any(r => r.IsMatch(l)) && l.Length < 60) continue;
            kept.Add(l);
        }

        var s = string.Join("\n", kept);
        // collapse the title/source/date preamble that some templates keep inside the body div
        s = Regex.Replace(s, @"^\s*(发布时间|时间|来源|发布机构)[:：][^\n]{0,40}\n", "", RegexOptions.Multiline);
        return s.Length > 30000 ? s[..30000] : s;
    }

    /// <summary>Removes the duplicated headline and the metadata preamble that some
    /// templates keep inside the body container (发布时间 / 来源 / 字号 / 打印 …).</summary>
    public static string CleanArticleBody(string body, string? title)
    {
        if (string.IsNullOrWhiteSpace(body)) return "";
        var t = body.TrimStart();
        if (!string.IsNullOrWhiteSpace(title))
        {
            var titleTrim = title.Trim();
            if (titleTrim.Length > 5)
            {
                if (t.StartsWith(titleTrim, StringComparison.Ordinal))
                    t = t[titleTrim.Length..].TrimStart(' ', '\n', '\u3000', '\t');
                else if (t.StartsWith(titleTrim + " ", StringComparison.Ordinal))
                    t = t[(titleTrim.Length + 1)..].TrimStart(' ', '\n', '\u3000', '\t');
            }
        }
        t = Regex.Replace(t, @"^(发布时间|发布机构|来源|作者|阅读|字号|字体)[:：][^\n]{0,80}\n", "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^[^\n]{0,40}(发布时间|来源)[:：][^\n]{0,90}(打印本页|分享)[:：]?[^\n]{0,20}\n?", "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^(字号[:：])?\s*(默认|大|中|小|超大)\s*\n?", "", RegexOptions.Multiline);
        t = Regex.Replace(t, @"^打印本页\s*\n?", "", RegexOptions.Multiline);
        return t.Trim();
    }

    public static int CountCjk(string s)
    {
        if (string.IsNullOrEmpty(s)) return 0;
        var n = 0;
        foreach (var ch in s)
            if (ch >= 0x4E00 && ch <= 0x9FFF) n++;
        return n;
    }

    // ================= dates / titles =================

    private static readonly Regex[] DatePatterns =
    {
        new(@"(?<y>20\d{2})[-/年\.](?<m>\d{1,2})[-/月\.](?<d>\d{1,2})", RegexOptions.Compiled),
        new(@"(?<y>20\d{2})(?<m>\d{2})(?<d>\d{2})", RegexOptions.Compiled)
    };

    public static DateTime? ParseDate(string? s)
    {
        if (string.IsNullOrWhiteSpace(s)) return null;
        foreach (var rx in DatePatterns)
        {
            var m = rx.Match(s);
            if (!m.Success) continue;
            if (int.TryParse(m.Groups["y"].Value, out var y) &&
                int.TryParse(m.Groups["m"].Value, out var mo) &&
                int.TryParse(m.Groups["d"].Value, out var d) &&
                y >= 2000 && mo is >= 1 and <= 12 && d is >= 1 and <= 31)
            {
                try { return new DateTime(y, mo, d); } catch { }
            }
        }
        return null;
    }

    private static readonly Regex LabeledDateRx = new(
        @"(?:发布时间|发布日期|发布于|成文日期|印发日期|时间)\s*[:：]?\s*(?<y>20\d{2})[-/年.](?<m>\d{1,2})[-/月.](?<d>\d{1,2})",
        RegexOptions.IgnoreCase | RegexOptions.Compiled);

    private static readonly Regex LooseDateRx = new(
        @"(?<y>20\d{2})-(?<m>\d{2})-(?<d>\d{2})", RegexOptions.Compiled);

    /// <summary>Some pages (notably www.gov.cn) publish the date in the page header
    /// rather than a meta tag or inside the body container.</summary>
    public static DateTime? ParseDateFromPage(string html)
    {
        if (string.IsNullOrWhiteSpace(html)) return null;
        var labeled = LabeledDateRx.Match(html);
        if (labeled.Success) return Build(labeled);
        var head = html.Length > 30000 ? html[..30000] : html;
        var loose = LooseDateRx.Match(head);
        return loose.Success ? Build(loose) : null;

        static DateTime? Build(Match m)
        {
            if (int.TryParse(m.Groups["y"].Value, out var y) &&
                int.TryParse(m.Groups["m"].Value, out var mo) &&
                int.TryParse(m.Groups["d"].Value, out var d) &&
                y >= 2000 && mo is >= 1 and <= 12 && d is >= 1 and <= 31)
            {
                try { return new DateTime(y, mo, d); } catch { }
            }
            return null;
        }
    }

    public static string DetectTitle(string html)
    {
        var meta = ExtractMetadata(html);
        if (!string.IsNullOrWhiteSpace(meta.Title)) return meta.Title;

        var og = Regex.Match(html, @"<meta[^>]+property=[""']og:title[""'][^>]+content=[""'](?<t>[^""']+)",
            RegexOptions.IgnoreCase);
        if (og.Success) return Clean(og.Groups["t"].Value);

        var m = Regex.Match(html, @"<title[^>]*>(?<t>.*?)</title>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        if (m.Success)
        {
            var t = Clean(StripTags(m.Groups["t"].Value));
            var cut = t.IndexOfAny(new[] { '_', '|' });
            if (cut > 6) t = t[..cut].Trim();
            // 【标题】-站点名  → keep the bracketed part
            var br = Regex.Match(t, @"^【(?<t>.+?)】");
            if (br.Success) return br.Groups["t"].Value;
            return t;
        }
        var h1 = Regex.Match(html, @"<h1[^>]*>(?<t>.*?)</h1>", RegexOptions.IgnoreCase | RegexOptions.Singleline);
        return h1.Success ? Clean(StripTags(h1.Groups["t"].Value)) : "";
    }

    public static string NormalizeUrl(string href, Uri baseUri)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(href)) return "";
            href = href.Trim();
            if (href.StartsWith("//")) return "https:" + href;
            if (Uri.TryCreate(href, UriKind.Absolute, out var abs)) return abs.ToString();
            if (Uri.TryCreate(baseUri, href, out var rel)) return rel.ToString();
        }
        catch { }
        return "";
    }

    public static string CanonicalKey(string url)
    {
        try
        {
            var u = new Uri(url);
            var path = u.AbsolutePath.TrimEnd('/');
            return (u.Host + path).ToLowerInvariant();
        }
        catch
        {
            return url.ToLowerInvariant();
        }
    }
}
