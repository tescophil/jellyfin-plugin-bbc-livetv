#!/usr/bin/env python3
"""Builds the plugin for each Jellyfin version and adds the release to manifest.json.

Usage: python3 release.py <version> "<changelog>"
<version> is the release for Jellyfin 10.11, e.g. 1.1.0.0. The Jellyfin 12 build gets the next third part
(1.1.1.0), so a 12.x server always sees its own build as the newest.
"""
import datetime
import hashlib
import json
import os
import subprocess
import sys
import tempfile
import zipfile

REPO = "tescophil/jellyfin-plugin-bbc-livetv"
GUID = "fbc49284-c2ba-4dac-856c-6934c7dcf709"
NAME = "BBC iPlayer Live TV"
TARGETS = [("12", "12.0.0.0", 1), ("10.11", "10.11.0.0", 0)]

version, changelog = sys.argv[1], sys.argv[2]
major, minor, patch, _ = (int(p) for p in version.split("."))
timestamp = datetime.datetime.now(datetime.timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ")
os.makedirs("dist", exist_ok=True)
manifest = json.load(open("manifest.json"))
entry = manifest[0]
entry["imageUrl"] = f"https://raw.githubusercontent.com/{REPO}/main/images/logo.png"

for jellyfin, abi, bump in TARGETS:
    ver = f"{major}.{minor}.{patch + bump}.0"
    out = tempfile.mkdtemp()
    subprocess.run(["dotnet", "publish", "Jellyfin.Plugin.BbcLiveTv/Jellyfin.Plugin.BbcLiveTv.csproj", "-c", "Release",
                    f"-p:JellyfinVersion={jellyfin}", f"-p:Version={ver}", f"-p:AssemblyVersion={ver}",
                    f"-p:FileVersion={ver}", "-o", out], check=True, stdout=subprocess.DEVNULL)
    meta = {"category": "LiveTV", "changelog": changelog, "description": entry["description"], "guid": GUID,
            "name": NAME, "overview": entry["overview"], "owner": entry["owner"], "targetAbi": abi,
            "timestamp": timestamp, "version": ver, "status": "Active", "autoUpdate": True,
            "assemblies": ["Jellyfin.Plugin.BbcLiveTv.dll"], "imagePath": "logo.png"}
    path = f"dist/bbc-iplayer-livetv_{ver}_jellyfin-{jellyfin}.zip"
    with zipfile.ZipFile(path, "w", zipfile.ZIP_DEFLATED) as z:
        z.write(os.path.join(out, "Jellyfin.Plugin.BbcLiveTv.dll"), "Jellyfin.Plugin.BbcLiveTv.dll")
        z.write("images/logo.png", "logo.png")
        z.writestr("meta.json", json.dumps(meta, indent=2))
    entry["versions"] = [v for v in entry["versions"] if v["version"] != ver]
    entry["versions"].append({"version": ver, "changelog": changelog, "targetAbi": abi,
                              "sourceUrl": f"https://raw.githubusercontent.com/{REPO}/main/{path}",
                              "checksum": hashlib.md5(open(path, "rb").read()).hexdigest(), "timestamp": timestamp})
    print(path)

entry["versions"].sort(key=lambda v: tuple(int(p) for p in v["version"].split(".")), reverse=True)
json.dump(manifest, open("manifest.json", "w"), indent=2)
