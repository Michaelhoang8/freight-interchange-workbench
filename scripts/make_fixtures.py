"""Construct fictional partner messages; airport codes come from the pinned public reference."""
from __future__ import annotations
import csv
import hashlib
import json
from pathlib import Path

ROOT = Path(__file__).resolve().parents[1]
DEST = ROOT / "data" / "fixtures"


def escape(value: str) -> str:
    return "".join("?" + c if c in ":+?'" else c for c in value)


def shipment(reference: str, document: str, origin: str, destination: str, packages: int, mass: str, description: str) -> tuple[list[str], dict]:
    segments = [f"UNH+{reference}+IFTMIN:D:01B:UN", f"BGM+610+{document}+9", "DTM+137:202611290500:203",
                f"CNT+11:{packages}", f"LOC+9+{origin}::3", f"LOC+11+{destination}::3",
                "NAD+CZ+++LOCAL TEST SHIPPER", "NAD+CN+++LOCAL TEST RECIPIENT",
                f"GID+1+{packages}:CT", "FTX+AAA+++" + escape(description), f"MEA+AAE+G+KGM:{mass}"]
    segments.append(f"UNT+{len(segments) + 1}+{reference}")
    canonical = {"reference": reference, "document": document, "issued": "2026-11-29T05:00", "origin": origin,
                 "destination": destination, "consignor": "LOCAL TEST SHIPPER", "consignee": "LOCAL TEST RECIPIENT",
                 "declaredPackages": packages, "goods": [{"number": 1, "packages": packages, "packaging": "CT",
                 "description": description, "grossKg": mass}]}
    return segments, canonical


def build(control: str = "LAB0001", *, unknown: bool = False, changed: bool = False) -> tuple[bytes, dict]:
    first, a = shipment("M1", "FIXTURE-001", "QQQ" if unknown else "YYC", "YVR", 12,
                        "126.5" if changed else "125.5", "SAMPLE'S PARTS + CAFÉ? TEST ONLY")
    second, b = shipment("M2", "FIXTURE-002", "YUL", "YYZ", 8, "44.125", "FICTIONAL TEST PACKAGES")
    wire = "UNA:+.? '\n" + "'\n".join([f"UNB+UNOC:3+LOCAL_TEST_A+LOCAL_TEST_B+261129:0500+{control}", *first, *second,
                                        f"UNZ+2+{control}"]) + "'\n"
    canonical = {"profile": "air-freight-iftmin-01b-v1", "sender": "LOCAL_TEST_A", "recipient": "LOCAL_TEST_B",
                 "controlReference": control, "created": "2026-11-29T05:00", "messages": [a, b]}
    return wire.encode("latin-1"), canonical


def main() -> None:
    DEST.mkdir(exist_ok=True)
    with (ROOT / "data/airports.csv").open(encoding="utf-8", newline="") as source:
        rows = list(csv.DictReader(source))
    assert all(sum(row["iata_code"] == code for row in rows) == 1 for code in ["YYC", "YVR", "YUL", "YYZ"])
    assert not any(row["iata_code"] == "QQQ" for row in rows)
    valid, canonical = build()
    fixtures = {
        "accepted.edi": (valid, "Two fictional shipments using real Canadian IATA references", "Accepted"),
        "canonical.json": ((json.dumps(canonical, ensure_ascii=False, indent=2) + "\n").encode("utf-8"), "Same semantics delivered as JSON", "Duplicate"),
        "wrong-count.edi": (build("LAB0002")[0].replace(b"UNT+12+M1", b"UNT+11+M1"), "Incorrect message segment count", "Quarantined"),
        "unknown-airport.edi": (build("LAB0003", unknown=True)[0], "Unrecognized endpoint in pinned reference", "Quarantined"),
        "control-conflict.edi": (build(changed=True)[0], "Previously accepted control reference with changed goods mass", "Quarantined"),
        "corrected.edi": (build("LAB0004")[0], "Reviewed fixture with a fresh control reference", "Accepted"),
        "dangling-release.edi": (build("LAB0005")[0][:-3] + b"?", "Truncated wire ending in a release character", "Quarantined"),
    }
    manifest = []
    for name, (body, purpose, expected) in fixtures.items():
        (DEST / name).write_bytes(body)
        manifest.append({"file": name, "purpose": purpose, "expected_seed_state": expected, "bytes": len(body),
                         "sha256": hashlib.sha256(body).hexdigest(), "scope": "Generated fictional test traffic"})
    (DEST / "manifest.json").write_text(json.dumps(manifest, indent=2) + "\n", encoding="utf-8")
    (DEST / "expected-canonical.json").write_text(json.dumps(canonical, ensure_ascii=False, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"fixtures": len(fixtures), "source_records": len(rows), "shipment_scope": "fictional test fixtures only"}))


if __name__ == "__main__":
    main()
