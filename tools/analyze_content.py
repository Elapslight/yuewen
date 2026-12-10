import re, io, os
OUT = r"D:\AI work\projects\yuewei\fixtures"
lines = []
def log(s): lines.append(str(s))

def strip(s):
    s = re.sub(r"<(script|style)[^>]*>.*?</\1>", " ", s, flags=re.S | re.I)
    s = re.sub(r"<[^>]+>", " ", s)
    s = re.sub(r"&nbsp;", " ", s)
    return re.sub(r"\s+", " ", s).strip()

def cjk(s): return len(re.findall(r"[\u4e00-\u9fff]", s))

for site in ["gov.cn", "ndrc", "ah.gov", "fzggw.ah"]:
    fn = os.path.join(OUT, site + "-article.html")
    if not os.path.exists(fn): continue
    html = io.open(fn, encoding="utf-8").read()
    log(f"\n{'='*70}\n{site}  {len(html)} bytes  cjk_total={cjk(strip(html))}")
    # meta tags
    metas = re.findall(r'<meta[^>]+name=["\']([^"\']+)["\'][^>]+content=["\']([^"\']*)["\']', html, re.I)
    keep = [(n, c) for n, c in metas if n.lower() in
            ("pubdate", "articletitle", "contentsource", "columnname", "author", "keywords", "description", "sitename")]
    for n, c in keep[:10]:
        log(f"  meta {n:14s} = {c[:70]}")

    # anchors count and p count
    log(f"  <p> blocks: {len(re.findall(r'<p\b', html, re.I))}, anchors: {len(re.findall(r'<a\b', html, re.I))}")

    # nesting-aware candidate scan
    clean = re.sub(r"<(script|style|noscript)[^>]*>.*?</\1>", " ", html, flags=re.S | re.I)
    clean = re.sub(r"<!--.*?-->", " ", clean, flags=re.S)
    stack = []
    cands = []
    pos = 0
    for m in re.finditer(r"<(/?)([a-zA-Z][\w:\-]*)([^>]*)>", clean):
        name = m.group(2).lower()
        closing = m.group(1) == "/"
        if closing:
            # pop matching
            idx = None
            for i in range(len(stack) - 1, -1, -1):
                if stack[i]["name"] == name:
                    idx = i
                    break
            if idx is not None:
                el = stack[idx]
                del stack[idx:]
                if el["close"] < 0:
                    el["close"] = m.start()
                    inner = clean[el["open"]:m.start()]
                    txt = strip(inner)
                    if len(txt) > 120:
                        attrs = el["attrs"]
                        idm = re.search(r'id=["\']([^"\']+)["\']', attrs, re.I)
                        clm = re.search(r'class=["\']([^"\']+)["\']', attrs, re.I)
                        cands.append({
                            "tag": name, "id": idm.group(1) if idm else "",
                            "cls": clm.group(1) if clm else "",
                            "cjk": cjk(txt), "len": len(txt), "text": txt,
                        })
        else:
            selfclose = m.group(3).rstrip().endswith("/") or name in ("br", "img", "input", "meta", "link", "hr", "source")
            if not selfclose:
                stack.append({"name": name, "attrs": m.group(3), "open": m.end(), "close": -1})
    # score & show top 10 with penalties
    BAD = re.compile(r"nav|menu|footer|header|crumb|sidebar|bread|share|copyright|banner|search|login|topbar|toolbar|related|recommend|hotword", re.I)
    GOOD = re.compile(r"content|article|zoom|text|detail|main|body|pages|TRS|info|con", re.I)
    for c in cands:
        score = c["cjk"] * 2 + c["len"] // 4
        tag = c["cls"] + " " + c["id"]
        if BAD.search(tag): score -= c["len"] * 2
        if GOOD.search(tag): score += 400
        c["score"] = score
    cands.sort(key=lambda x: -x["score"])
    log("  top containers by score:")
    for c in cands[:8]:
        log(f"    score={c['score']:6d} cjk={c['cjk']:5d} len={c['len']:6d} <{c['tag']} id='{c['id']}' class='{c['cls'][:50]}'>")
        log(f"       text: {c['text'][:110]}")
    if cands:
        best = cands[0]
        log(f"  BEST TEXT ({len(best['text'])} chars): {best['text'][:300]}")

io.open(os.path.join(OUT, "content-analysis.txt"), "w", encoding="utf-8").write("\n".join(lines))
print("done")
