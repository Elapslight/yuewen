using System.Text.RegularExpressions;
using Yuewei.Models;

namespace Yuewei.Services;

public sealed class KeywordMatch
{
    public string Keyword { get; set; } = "";
    public string Group { get; set; } = "";
    public int Weight { get; set; }
    public bool InTitle { get; set; }
    public int Hits { get; set; }
}

/// <summary>Local relevance scoring — the cheap half of "过滤". Runs on every item
/// before any token is spent, so the AI bill stays proportional to what matters.</summary>
public sealed class ScoringService
{
    private readonly List<(Keyword kw, string[] terms)> _terms;

    public ScoringService(IEnumerable<Keyword> keywords)
    {
        _terms = keywords.Where(k => k.Enabled && !string.IsNullOrWhiteSpace(k.Text))
            .Select(k =>
            {
                var list = new List<string> { k.Text.Trim() };
                if (!string.IsNullOrWhiteSpace(k.Aliases))
                {
                    foreach (var a in k.Aliases.Split(new[] { '|', ',', '，', '；', ';', ' ' },
                                 StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
                        if (a.Length >= 2) list.Add(a);
                }
                return (k, list.Distinct(StringComparer.OrdinalIgnoreCase).ToArray());
            })
            .ToList();
    }

    public int KeywordCount => _terms.Count;

    public List<KeywordMatch> Match(string title, string content)
    {
        var res = new List<KeywordMatch>();
        if (_terms.Count == 0) return res;
        var body = content ?? "";
        foreach (var (kw, terms) in _terms)
        {
            var hits = 0;
            var inTitle = false;
            foreach (var t in terms)
            {
                var c = CountOccurrences(body, t);
                if (c > 0) hits += c;
                if (!inTitle && title.Contains(t, StringComparison.OrdinalIgnoreCase)) inTitle = true;
            }
            if (hits == 0 && !inTitle) continue;
            res.Add(new KeywordMatch
            {
                Keyword = kw.Text,
                Group = kw.Group,
                Weight = Math.Max(1, kw.Weight),
                InTitle = inTitle,
                Hits = hits
            });
        }
        return res.OrderByDescending(m => m.InTitle).ThenByDescending(m => m.Weight).ToList();
    }

    private static int CountOccurrences(string haystack, string needle)
    {
        if (string.IsNullOrEmpty(haystack) || string.IsNullOrEmpty(needle)) return 0;
        var count = 0;
        var idx = 0;
        while ((idx = haystack.IndexOf(needle, idx, StringComparison.OrdinalIgnoreCase)) >= 0)
        {
            count++;
            idx += needle.Length;
            if (count > 30) break;
        }
        return count;
    }

    /// <summary>1..5. Title hits dominate, keyword weight adds, body density adds a little.</summary>
    public (int score, List<KeywordMatch> matches) Score(string title, string content)
    {
        var matches = Match(title, content);
        if (matches.Count == 0) return (1, matches);

        var s = 1.0;
        foreach (var m in matches)
        {
            s += m.InTitle ? 1.0 + 0.35 * Math.Min(3, m.Weight) : 0.3 * Math.Min(3, m.Weight);
            if (m.Hits >= 3) s += 0.2;
        }
        // title hits from several distinct keyword groups = broader relevance
        var groups = matches.Where(m => m.InTitle).Select(m => m.Group).Distinct().Count();
        s += Math.Min(1.0, groups * 0.25);

        var score = (int)Math.Round(Math.Clamp(s, 1, 5));
        return (score, matches);
    }
}
