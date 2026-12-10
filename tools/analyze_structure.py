import re, io, os, json
from collections import Counter

OUT = r"D:\AI work\projects\yuewei\fixtures"

def anchors(fn):
    html = io.open(fn, encoding="utf-8").read()
    res = []
    for m in re.finditer(r'<a\b([^>]*)>(.*?)</a>', html, re.I | re.S):
        attrs, inner = m.group(1), m.group(2)
        h = re.search(r'href=["\']([^"\']+)["\']', attrs, re.I)
        if not h: continue
        txt = re.sub(r'<[^>]+>', '', inner)
        txt = re.sub(r'\s+', ' ', txt).strip()
        res.append((h.group(1).strip(), txt))
    return res

lines = []
PATTERNS = {
    "gov.cn": [
        r"^https?://www\.gov\.cn/(?:yaowen|zhengce|home|xinwen|bumen)/[^\s?]*?content_\d+\.htm",
        r"^(?:\.\.?/)*[^\s?]*content_\d+\.htm",
    ],
    "ndrc": [
        r"^https?://www\.ndrc\.gov\.cn/[^\s?]*?t\d{8}_\d+\.html",
        r"^\.\.?/[^\s?]*?t\d{8}_\d+\.html",
    ],
    "ah.gov": [r"ah\.gov\.cn"],
    "fzggw.ah": [r"fzggw\.ah\.gov\.cn"],
}

for site in ["gov.cn", "gov.cn-yaowen", "gov.cn-zhengce", "ndrc", "ndrc-xwdt", "ah.gov", "fzggw.ah"]:
    fn = os.path.join(OUT, site + ".html")
    if not os.path.exists(fn): continue
    a = anchors(fn)
    lines.append(f"\n===== {site}  ({len(a)} anchors)")
    # URL shape census
    shapes = Counter()
    for h, t in a:
        s = re.sub(r'\d', '#', h)
        s = re.sub(r'#[#]+', '#', s)
        shapes[s[:70]] += 1
    lines.append("-- URL 形态 top:")
    for s, n in shapes.most_common(10):
        lines.append(f"   {n:4d}  {s}")
    lines.append("-- 带日期的链接样本:")
    n = 0
    for h, t in a:
        if re.search(r'(20\d{2}[0-1]\d[0-3]\d|/20\d{2}[-/]\d{1,2}|t20\d{6})', h) and len(t) >= 8:
            lines.append(f"   {t[:40]:40s} | {h[:110]}")
            n += 1
            if n >= 12: break
    if n == 0:
        lines.append("-- 无日期链接，全部样本:")
        for h, t in a[:20]:
            lines.append(f"   {t[:40]:40s} | {h[:110]}")

io.open(os.path.join(OUT, "structure.txt"), "w", encoding="utf-8").write("\n".join(lines))
print("written", len(lines), "lines")
