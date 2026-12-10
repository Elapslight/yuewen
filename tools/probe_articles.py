import re, ssl, urllib.request, gzip, zlib, io, os
from urllib.parse import urljoin

OUT = r"D:\AI work\projects\yuewei\fixtures"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0")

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

def cjk(s): return len(re.findall(r"[\u4e00-\u9fff]", s))
def strip(s): return re.sub(r"\s+", " ", re.sub(r"<[^>]+>", " ", s)).strip()
def title(html):
    m = re.search(r"<title[^>]*>(.*?)</title>", html, re.I | re.S)
    return strip(m.group(1)) if m else ""
def h1(html):
    m = re.search(r"<h1[^>]*>(.*?)</h1>", html, re.I | re.S)
    return strip(m.group(1)) if m else ""

def containers(html):
    """Top candidate div/td containers by CJK body length, with id/class."""
    res = []
    for m in re.finditer(r"<(div|td|article|section)\b([^>]*)>(.*?)</\1>", html, re.I | re.S):
        attrs, body = m.group(2), m.group(3)
        if len(body) < 600: continue
        idm = re.search(r'id=["\']([^"\']+)["\']', attrs, re.I)
        clm = re.search(r'class=["\']([^"\']+)["\']', attrs, re.I)
        ident = (idm.group(1) if idm else "") + ("." + clm.group(1) if clm else "")
        if not ident: continue
        res.append((cjk(strip(body)), ident, cjk(body)))
    res.sort(reverse=True)
    return res[:8]

LISTS = {
    "gov.cn": r"https?://www\.gov\.cn/[^\s?]*?content_\d+\.htm",
    "ndrc": r"https?://www\.ndrc\.gov\.cn/[^\s?]*?t\d{8}_\d+\.html",
    "ah.gov": r"https?://www\.ah\.gov\.cn/(?:zwyw|zwgk|public|content)/[^\s?]+\.html",
    "fzggw.ah": r"https?://fzggw\.ah\.gov\.cn/(?:ywdt|public|gzcy)/[^\s?]+\.html",
}
PROBE = {
    "gov.cn": ["https://www.gov.cn/zhengce/", "https://www.gov.cn/zhengce/zhengceku/",
               "https://www.gov.cn/yaowen/liebiao/index.htm", "https://www.gov.cn/xinwen/",
               "https://www.gov.cn/zhengce/jiedu/"],
    "ndrc": ["https://www.ndrc.gov.cn/xxgk/zcfb/fzggwl/", "https://www.ndrc.gov.cn/xxgk/zcfb/tz/"],
    "ah.gov": ["https://www.ah.gov.cn/zwyw/zyzz/index.html", "https://www.ah.gov.cn/zwgk/"],
    "fzggw.ah": ["https://fzggw.ah.gov.cn/ywdt/", "https://fzggw.ah.gov.cn/"],
}
ARTICLES = {
    "gov.cn": "https://www.gov.cn/yaowen/liebiao/202612/content_7088220.htm",
    "ndrc": "https://www.ndrc.gov.cn/xwdt/tzgg/202612/t20261201_1409186.html",
    "ah.gov": "https://www.ah.gov.cn/zwyw/jryw/565561811.html",
    "fzggw.ah": "https://fzggw.ah.gov.cn/ywdt/tzgg/150755731.html",
}

lines = []
def log(s):
    lines.append(s); print(s.encode("ascii", "replace").decode())

log("=========== 列表页探测 ===========")
for site, urls in PROBE.items():
    pat = re.compile(LISTS[site])
    for url in urls:
        try:
            st, final, html = fetch(url)
            found = 0
            for m in re.finditer(r'<a\b([^>]*)>(.*?)</a>', html, re.I | re.S):
                h = re.search(r'href=["\']([^"\']+)["\']', m.group(1), re.I)
                if not h: continue
                href = urljoin(final, h.group(1).strip())
                txt = strip(m.group(2))
                if len(txt) >= 8 and pat.search(href): found += 1
            log(f"{site:10s} {st} {len(html)/1024:7.1f}KB art={found:3d}  {url}")
        except Exception as e:
            log(f"{site:10s} ERR {e}  {url}")

log("")
log("=========== 正文页结构 ===========")
for site, url in ARTICLES.items():
    try:
        st, final, html = fetch(url)
        fn = os.path.join(OUT, site + "-article.html")
        io.open(fn, "w", encoding="utf-8").write(html)
        log(f"\n--- {site}  {st}  {len(html)/1024:.1f}KB")
        log(f"    title: {title(html)[:90]}")
        log(f"    h1   : {h1(html)[:90]}")
        for c, ident, rawlen in containers(html):
            log(f"    cjk={c:5d}  {ident[:70]}")
    except Exception as e:
        log(f"{site} ERROR {e}")

io.open(os.path.join(OUT, "structure2.txt"), "w", encoding="utf-8").write("\n".join(lines))
