using Yuewei.Models;

namespace Yuewei.Services;

/// <summary>
/// Publish-date window for a crawl (v1.2.0). Lets the user restrict a crawl to articles
/// published on a given day or inside a date range; the filter is applied twice:
/// list-page candidates (skip fetching obviously old links) and the parsed article date
/// (drop pages outside the window that had no date on the list).
/// </summary>
public readonly record struct CrawlWindow(DateTime? From, DateTime? To)
{
    /// <summary>The six modes shown in 设置 › 抓取日期范围; index order must match the combo box.</summary>
    public static readonly string[] Modes = { "all", "today", "last3", "last7", "last30", "custom" };

    public bool IsBounded => From.HasValue || To.HasValue;

    public bool Contains(DateTime value)
    {
        var day = value.Date;
        if (From is { } from && day < from) return false;
        if (To is { } to && day > to) return false;
        return true;
    }

    public string Describe()
    {
        if (!IsBounded) return "全部日期";
        if (From is { } one && To is { } two && one == two) return one.ToString("yyyy-MM-dd") + "（当天发布）";
        if (From is { } f && To is { } t) return $"{f:yyyy-MM-dd} ~ {t:yyyy-MM-dd}";
        if (From is { } onlyFrom) return $"{onlyFrom:yyyy-MM-dd} 起";
        return $"{To:yyyy-MM-dd} 前";
    }

    /// <summary>Resolve the settings into a concrete window; invalid custom input falls back to "all".</summary>
    public static CrawlWindow FromSettings(AppSettings settings, DateTime? now = null)
    {
        var today = (now ?? DateTime.Now).Date;
        switch ((settings.CrawlDateMode ?? "all").Trim().ToLowerInvariant())
        {
            case "today": return new CrawlWindow(today, today);
            case "last3": return new CrawlWindow(today.AddDays(-2), today);
            case "last7": return new CrawlWindow(today.AddDays(-6), today);
            case "last30": return new CrawlWindow(today.AddDays(-29), today);
            case "custom":
                var from = ParseDate(settings.CrawlDateFrom);
                var to = ParseDate(settings.CrawlDateTo);
                if (from == null && to == null) return new CrawlWindow(null, null);
                if (from is { } f && to is { } t && f > t) (from, to) = (to, f);
                return new CrawlWindow(from, to);
            default: return new CrawlWindow(null, null);
        }
    }

    private static DateTime? ParseDate(string? text) =>
        DateTime.TryParse(text, out var d) ? d.Date : null;
}
