import re, ssl, json, urllib.request, gzip, zlib, io, os

OUT = r"D:\AI work\projects\yuewei\fixtures"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0")

ART_PATTERNS = {
    "gov.cn":    r"https?://www\.gov\.cn/[^\s?]*?content_\d+\.htm",
    "ndrc":      r"https?://www\.ndrc\.gov\.cn/[^\s?]*?t\d{8}_\d+\.html",
    "ah.gov":    r"https?://www\.ah\.gov\.cn/(?:zwyw|zwgk|public|content)/[^\s?]+\.html",
    "fzggw.ah":  r"https?://fzggw\.ah\.gov\.cn/(?:ywdt|public|gzcy)/[^\s?]+\.html",
}

LISTS = {
    "gov.cn":   ["https://www.gov.cn/yaowen/liebiao/", "https://www.gov.cn/zhengce/zuixin/"],
    "ndrc":     ["https://www.ndrc.gov.cn/xwdt/", "https://www.ndrc.gov.cn/xwdt/xwfb/",
                 "https://www.ndrc.gov.cn/xwdt/tzgg/"],
    "ah.gov":   ["https://www.ah.gov.cn/zwyw/jryw/index.html", "https://www.ah.gov.cn/zwgk/zctc/index.html"],
    "fzggw.ah": ["https://fzggw.ah.gov.cn/ywdt/gzdt/", "https://fzggw.ah.gov.cn/ywdt/fgyw/",
                 "https://fzggw.ah.gov.cn/ywdt/tzgg/"],
}

def fetch(url):
    req = urllib.request.Request(url, headers={
        "User-Agent": UA,
        "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
        "Accept-Language": "zh-CN,zh;q=0.9",
        "Accept-Encoding": "gzip, deflate",
        "Connection": "close",
    })
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    with urllib.request.urlopen(req, timeout=30, context=ctx) as r:
        raw = r.read()
        enc = r.headers.get("Content-Encoding", "")
        if "gzip" in enc: raw = gzip.decompress(raw)
        elif "deflate" in enc:
            try: raw = zlib.decompress(raw)
            except zlib.error: raw = zlib.decompress(raw, -zlib.MAX_WBITS)
        ctype = r.headers.get("Content-Type", "")
        m = re.search(r"charset=([\w\-]+)", ctype or "", re.I)
        cs = (m.group(1).lower() if m else "utf-8")
        if cs in ("gb2312", "gbk", "gb18030"): cs = "gb18030"
        try: html = raw.decode(cs, "replace")
        except LookupError: html = raw.decode("utf-8", "replace")
        return r.status, r.geturl(), html

lines = []
def log(s):
    lines.append(s); print(s.encode("ascii", "replace").decode())

for site, urls in LISTS.items():
    pat = re.compile(ART_PATTERNS[site])
    for i, url in enumerate(urls):
        name = f"{site}-list{i+1}"
        try:
            st, final, html = fetch(url)
            io.open(os.path.join(OUT, name + ".html"), "w", encoding="utf-8").write(html)
            found = []
            for m in re.finditer(r'<a\b([^>]*)>(.*?)</a>', html, re.I | re.S):
                h = re.search(r'href=["\']([^"\']+)["\']', m.group(1), re.I)
                if not h: continue
                href = h.group(1).strip()
                if href.startswith("//"): href = "https:" + href
                elif href.startswith("/"):
                    from urllib.parse import urljoin; href = urljoin(final, href)
                elif not href.startswith("http"):
                    from urllib.parse import urljoin; href = urljoin(final, href)
                txt = re.sub(r"<[^>]+>", "", m.group(2))
                txt = re.sub(r"\s+", " ", txt).strip()
                if len(txt) >= 8 and pat.search(href):
                    found.append((href, txt))
            log(f"{name:16s} {st} {len(html)/1024:7.1f}KB  articles={len(found):3d}  {final}")
            for href, txt in found[:3]:
                log(f"      {txt[:34]:36s} {href[:96]}")
        except Exception as e:
            log(f"{name:16s} ERROR {e}")

io.open(os.path.join(OUT, "fetch2.txt"), "w", encoding="utf-8").write("\n".join(lines))
