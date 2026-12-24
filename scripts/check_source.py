"""Verify the frozen public reference; optionally restore it from its pinned publisher URL."""
import argparse
import hashlib
import json
from pathlib import Path
import urllib.request

ROOT = Path(__file__).resolve().parents[1]
parser = argparse.ArgumentParser()
parser.add_argument("--download", action="store_true")
args = parser.parse_args()
manifest = json.loads((ROOT / "data/source-manifest.json").read_text())
path = ROOT / "data" / manifest["file"]
if args.download:
    temporary = path.with_suffix(".download")
    try:
        with urllib.request.urlopen(manifest["download_url"], timeout=60) as response, temporary.open("wb") as output:
            size = 0
            while chunk := response.read(65536):
                size += len(chunk)
                if size > manifest["bytes"]:
                    raise ValueError("Publisher payload exceeds pinned size")
                output.write(chunk)
        raw = temporary.read_bytes()
        if len(raw) != manifest["bytes"] or hashlib.sha256(raw).hexdigest() != manifest["sha256"]:
            raise ValueError("Downloaded source differs from pinned snapshot; existing file retained")
        temporary.replace(path)
    finally:
        temporary.unlink(missing_ok=True)
raw = path.read_bytes()
if len(raw) != manifest["bytes"] or hashlib.sha256(raw).hexdigest() != manifest["sha256"]:
    raise ValueError("Source bytes differ from the manifest")
fixtures = json.loads((ROOT / "data/fixtures/manifest.json").read_text())
for entry in fixtures:
    fixture = (ROOT / "data/fixtures" / entry["file"]).read_bytes()
    if len(fixture) != entry["bytes"] or hashlib.sha256(fixture).hexdigest() != entry["sha256"]:
        raise ValueError("Generated fixture differs from its manifest: " + entry["file"])
print(json.dumps({"source_verified": True, "bytes": len(raw), "sha256": manifest["sha256"], "fixture_files_verified": len(fixtures)}))
