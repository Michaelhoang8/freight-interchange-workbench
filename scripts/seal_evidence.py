"""Detect accidental evidence changes; hashes are not an external authenticity attestation."""
import argparse
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
MANIFEST = ROOT / "docs/evidence/artifact-manifest.json"
parser = argparse.ArgumentParser()
parser.add_argument("--write", action="store_true", help="Record the artifacts from a newly completed run")
args = parser.parse_args()
paths = [ROOT / "data/source-manifest.json", ROOT / "data/airports.csv", ROOT / "data/OURAIRPORTS-LICENSE.txt"]
for directory in ["data/fixtures", "docs/evidence", "docs/screenshots", "docs/media"]:
    paths.extend(p for p in (ROOT / directory).glob("*") if p.is_file() and p != MANIFEST)
inventory = {}
for path in sorted(paths):
    with path.open("rb") as stream:
        digest = hashlib.file_digest(stream, "sha256").hexdigest()
    inventory[path.relative_to(ROOT).as_posix()] = {"bytes": path.stat().st_size, "sha256": digest}
if args.write:
    MANIFEST.write_text(json.dumps({"scope": "File integrity, not a digital signature or external attestation.", "files": inventory}, indent=2) + "\n", encoding="utf-8")
else:
    expected = json.loads(MANIFEST.read_text())["files"]
    if expected != inventory:
        changed = sorted(key for key in expected.keys() | inventory.keys() if expected.get(key) != inventory.get(key))
        raise ValueError("Artifact inventory changed: " + ", ".join(changed))
print(json.dumps({"artifacts_verified" if not args.write else "artifacts_recorded": len(inventory)}))
