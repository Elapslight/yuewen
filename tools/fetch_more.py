import re, ssl, urllib.request, gzip, zlib, io, os
OUT = r"D:\AI work\projects\yuewei\fixtures"
UA = ("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 "
      "(KHTML, like Gecko) Chrome/131.0.0.0 Safari/537.36 Edg/131.0.0.0")

def fetch(url):
    req = urllib.request.Request(url, headers={"User-Agent": UA, "Accept-Language": "zh-CN,zh;q=0.9",
                                               "Accept-Encoding": "gzip, deflate", "Connection": "close"})
    ctx = ssl.create_default_context(); ctx.check_hostname = False; ctx.verify_mode = ssl.CERT_NONE
    with urllib.request.urlopen(req, timeout=30, context=ctx) as r:
        raw = r.read()
        if "gzip" in r.headers.get("Content-Encoding", ""): raw = gzip.decompress(raw)
        m = re.search(r"charset=([\w\-]+)", r.headers.get("Content-Type", ""), re.I)
        cs = m.group(1).lower() if m else "utf-8"
        if cs in ("gb2312", "gbk", "gb18030"): cs = "gb18030"
        return raw.decode(cs, "replace"), r.geturl()

for name, url in {
    "gov.cn-zhengce": "https://www.gov.cn/zhengce/",
    "fzggw.ah-article2": "https://fzggw.ah.gov.cn/ywdt/tzgg/150750901.html",
}.items():
    html, final = fetch(url)
    io.open(os.path.join(OUT, name + ".html"), "w", encoding="utf-8").write(html)
    n = len(re.findall(r'content_\d+\.htm|t\d{8}_\d+\.html', html))
    print(f"{name:20s} {len(html)/1024:7.1f}KB  {final}")
