import re, ssl, sys, json, urllib.request, urllib.error, gzip, zlib, io, os, time

OUT = r"D:\AI work\projects\yuewei\fixtures"
os.makedirs(OUT, exist_ok=True)

UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0")

PAGES = {
    "gov.cn":        "https://www.gov.cn/",
    "gov.cn-yaowen": "https://www.gov.cn/yaowen/index.htm",
    "gov.cn-zhengce":"https://www.gov.cn/zhengce/zuixin/index.htm",
    "ndrc":          "https://www.ndrc.gov.cn/",
    "ndrc-xwdt":     "https://www.ndrc.gov.cn/xwdt/",
    "ndrc-zcfb":     "https://www.ndrc.gov.cn/xxgk/zcfb/",
    "ah.gov":        "https://www.ah.gov.cn/",
    "fzggw.ah":      "https://fzggw.ah.gov.cn/",
}

def fetch(url):
    req = urllib.request.Request(url, headers={
        "User-Agent": UA,
        "Accept": "text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8",
        "Accept-Language": "zh-CN,zh;q=0.9",
        "Accept-Encoding": "gzip, deflate",
        "Connection": "close",
    })
    ctx = ssl.create_default_context()
    ctx.check_hostname = False
    ctx.verify_mode = ssl.CERT_NONE
    with urllib.request.urlopen(req, timeout=25, context=ctx) as r:
        raw = r.read()
        enc = r.headers.get("Content-Encoding", "")
        if "gzip" in enc:
            raw = gzip.decompress(raw)
        elif "deflate" in enc:
            try: raw = zlib.decompress(raw)
            except zlib.error: raw = zlib.decompress(raw, -zlib.MAX_WBITS)
        return r.status, r.geturl(), r.headers.get("Content-Type", ""), raw

def decode(raw, ctype):
    m = re.search(r"charset=([\w\-]+)", ctype or "", re.I)
    if m:
        cs = m.group(1).lower()
        cs = "gb18030" if cs in ("gb2312", "gbk", "gb18030") else cs
        try: return raw.decode(cs, "replace"), cs
        except LookupError: pass
    m = re.search(rb"charset=[\"']?([\w\-]+)", raw[:4096], re.I)
    if m:
        cs = m.group(1).decode().lower()
        cs = "gb18030" if cs in ("gb2312", "gbk", "gb18030") else cs
        try: return raw.decode(cs, "replace"), cs
        except LookupError: pass
    try: return raw.decode("utf-8"), "utf-8"
    except UnicodeDecodeError: return raw.decode("gb18030", "replace"), "gb18030"

report = {}
for name, url in PAGES.items():
    try:
        st, final, ctype, raw = fetch(url)
        html, cs = decode(raw, ctype)
        path = os.path.join(OUT, name + ".html")
        with io.open(path, "w", encoding="utf-8") as f:
            f.write(html)
        links = re.findall(r'<a\b[^>]*href=["\']([^"\']+)["\'][^>]*>(.*?)</a>', html, re.I | re.S)
        anchors = len(links)
        report[name] = dict(status=st, final=final, ctype=ctype, charset=cs,
                            bytes=len(raw), chars=len(html), anchors=anchors, file=path)
        print(f"{name:16s} {st} {cs:8s} {len(raw)/1024:8.1f}KB  anchors={anchors:5d}  {final}")
    except Exception as e:
        report[name] = dict(error=str(e), url=url)
        print(f"{name:16s} ERROR {e}")

with io.open(os.path.join(OUT, "fetch-report.json"), "w", encoding="utf-8") as f:
    json.dump(report, f, ensure_ascii=False, indent=2)
