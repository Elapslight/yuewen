import os, ssl, sys, urllib.request, zipfile, shutil, json

NUGET = os.environ.get("NUGET_PACKAGES") or r"D:\AI work\projects\yuewei\.nuget"
UA = "Yuewei-CI/1.0"
CTX = ssl.create_default_context()

PACKS = [
    ("microsoft.netcore.app.runtime.win-x64", "8.0.31"),
    ("microsoft.windowsdesktop.app.runtime.win-x64", "8.0.31"),
    ("microsoft.aspnetcore.app.runtime.win-x64", "8.0.31"),
]

def download(pkg_id, version):
    dest_dir = os.path.join(NUGET, pkg_id, version)
    marker = os.path.join(dest_dir, ".nupkg.metadata")  # what NuGet writes after install
    if os.path.isdir(dest_dir) and os.listdir(dest_dir):
        print(f"  exists: {pkg_id} {version}")
        return True
    os.makedirs(dest_dir, exist_ok=True)
    url = f"https://api.nuget.org/v3-flatcontainer/{pkg_id}/{version}/{pkg_id}.{version}.nupkg"
    nupkg = os.path.join(dest_dir, f"{pkg_id}.{version}.nupkg")
    print(f"  downloading {pkg_id} {version} ...")
    req = urllib.request.Request(url, headers={"User-Agent": UA})
    with urllib.request.urlopen(req, timeout=120, context=CTX) as r:
        data = r.read()
    with open(nupkg, "wb") as f:
        f.write(data)
    # check zip integrity first
    import hashlib, json
    h = hashlib.sha512(data).digest()
    with open(os.path.join(dest_dir, ".nupkg.sha512"), "w") as f:
        import base64
        f.write(base64.b64encode(h).decode())
    with open(marker, "w") as f:
        json.dump({"version": 2, "contentHash": "sha512-" + __import__("base64").b64encode(h).decode(), "source": "https://api.nuget.org/v3/index.json"}, f)
    with zipfile.ZipFile(nupkg) as z:
        bad = z.testzip()
        if bad:
            raise RuntimeError("corrupt nupkg: " + bad)
        names = z.namelist()
        z.extractall(dest_dir)
    print(f"    {len(data)/1024/1024:.1f} MB, {len(names)} entries")
    return True

ok = True
for pid, ver in PACKS:
    try:
        download(pid, ver)
    except Exception as e:
        ok = False
        print(f"  FAILED {pid} {ver}: {e}")
print("done, ok=" + str(ok))
