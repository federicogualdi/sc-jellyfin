"""Prepend a version entry to manifest.json (Jellyfin plugin repository format)."""
import hashlib, json, os, sys
from datetime import datetime, timezone

zip_path, repo, version = sys.argv[1:4]
meta = json.load(open("jellyfin-plugin/meta.json"))
checksum = hashlib.md5(open(zip_path, "rb").read()).hexdigest().upper()
entry = {
    "version": version,
    "changelog": os.environ.get("CHANGELOG", f"Release {version}"),
    "targetAbi": meta["targetAbi"],
    "sourceUrl": f"https://github.com/{repo}/releases/download/plugin-v{version}/{os.path.basename(zip_path)}",
    "checksum": checksum,
    "timestamp": datetime.now(timezone.utc).strftime("%Y-%m-%dT%H:%M:%SZ"),
}
try:
    manifest = json.load(open("manifest.json"))
except FileNotFoundError:
    manifest = [{k: meta[k] for k in ("guid", "name", "description", "overview", "owner", "category")} | {"versions": []}]
plugin = manifest[0]
plugin["versions"] = [v for v in plugin["versions"] if v["version"] != version]
plugin["versions"].insert(0, entry)
json.dump(manifest, open("manifest.json", "w"), indent=2)
