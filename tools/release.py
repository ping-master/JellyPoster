#!/usr/bin/env python3
"""Package the built plugin for a Jellyfin plugin repository.

Run ./build.sh first. This script reads out/meta.json, writes out/jellyposter_<version>.zip (it contains only the
plugin DLL; Jellyfin writes meta.json itself and fetches the image from imageUrl) and adds or replaces the entry for
this version in manifest.json. The ZIP is reproducible: the same DLL always gives the same checksum.

  python3 tools/release.py \\
      --base-url  https://github.com/<owner>/<repo>/releases/download/v<version> \\
      --image-url https://raw.githubusercontent.com/<owner>/<repo>/main/assets/jellyfin-plugin-jellyposter.png
"""
import argparse
import hashlib
import json
import pathlib
import zipfile

DLL = "Jellyfin.Plugin.JellyPoster.dll"


def main():
    ap = argparse.ArgumentParser(description=__doc__, formatter_class=argparse.RawDescriptionHelpFormatter)
    ap.add_argument("--base-url", required=True, help="address of the folder the ZIP will be downloaded from")
    ap.add_argument("--image-url", required=True, help="address of the catalog image")
    ap.add_argument("--out", default="out", help="build output folder (default: out)")
    ap.add_argument("--manifest", default="manifest.json", help="repository manifest to update (default: manifest.json)")
    a = ap.parse_args()

    out = pathlib.Path(a.out)
    meta = json.loads((out / "meta.json").read_text(encoding="utf-8"))
    version = meta["version"]

    # fixed timestamp and mode, so the checksum depends on the DLL alone
    zip_path = out / f"jellyposter_{version}.zip"
    info = zipfile.ZipInfo(DLL, date_time=(1980, 1, 1, 0, 0, 0))
    info.compress_type = zipfile.ZIP_DEFLATED
    info.external_attr = 0o644 << 16
    with zipfile.ZipFile(zip_path, "w") as z:
        z.writestr(info, (out / DLL).read_bytes(), compresslevel=9)
    checksum = hashlib.md5(zip_path.read_bytes()).hexdigest()  # Jellyfin's manifest format uses MD5

    manifest_path = pathlib.Path(a.manifest)
    manifest = json.loads(manifest_path.read_text(encoding="utf-8")) if manifest_path.exists() else []
    plugin = next((p for p in manifest if p.get("guid") == meta["guid"]), None)
    if plugin is None:
        plugin = {"guid": meta["guid"], "versions": []}
        manifest.append(plugin)
    plugin.update({
        "name": meta["name"],
        "description": meta["description"],
        "overview": meta["overview"],
        "owner": meta["owner"],
        "category": meta["category"],
        "imageUrl": a.image_url,
    })
    entry = {
        "version": version,
        "changelog": meta["changelog"],
        "targetAbi": meta["targetAbi"],
        "sourceUrl": f"{a.base_url.rstrip('/')}/{zip_path.name}",
        "checksum": checksum,
        "timestamp": meta["timestamp"],
    }
    plugin["versions"] = [entry] + [v for v in plugin["versions"] if v.get("version") != version]
    ordered = {k: plugin[k] for k in ("guid", "name", "description", "overview", "owner", "category", "imageUrl", "versions")}
    manifest[manifest.index(plugin)] = ordered
    manifest_path.write_text(json.dumps(manifest, indent=2, ensure_ascii=False) + "\n", encoding="utf-8")
    print(f"packaged: {zip_path} ({zip_path.stat().st_size} bytes, md5 {checksum}); {manifest_path} now lists "
          f"{len(ordered['versions'])} version(s)")


if __name__ == "__main__":
    main()
