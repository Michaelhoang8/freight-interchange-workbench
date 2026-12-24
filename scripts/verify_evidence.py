"""Independent Python oracle: public CSV, raw EDI/JSON, SQL projections and recovery evidence.

Does not import or execute the C# lexer, profile reader, serializer or stored procedures.
"""
from __future__ import annotations
import argparse
import base64
from collections import Counter, defaultdict
import csv
from datetime import datetime, timezone
from decimal import Decimal
import hashlib
import json
from pathlib import Path
from sql_evidence import query, write_json

ROOT = Path(__file__).resolve().parents[1]
EVIDENCE = ROOT / "docs/evidence"


def require(condition, message):
    if not condition:
        raise ValueError(message)


def split_released(text, delimiter, release):
    """Multipass split retaining releases until final component decoding."""
    pieces, current, position = [], [], 0
    while position < len(text):
        char = text[position]
        if char == release:
            require(position + 1 < len(text), "Dangling release")
            current.extend(text[position:position + 2])
            position += 2
            continue
        if char == delimiter:
            pieces.append("".join(current))
            current = []
        else:
            current.append(char)
        position += 1
    pieces.append("".join(current))
    return pieces


def unrelease(text, release):
    result, position = [], 0
    while position < len(text):
        if text[position] == release:
            position += 1
        require(position < len(text), "Dangling component release")
        result.append(text[position])
        position += 1
    return "".join(result)


def mass(value):
    return format(Decimal(value).normalize(), "f")


def parse_edi(raw):
    text = raw.decode("latin-1")
    component, element, decimal, release, terminator = ":", "+", ".", "?", "'"
    if text.startswith("UNA"):
        require(len(text) >= 9, "Incomplete UNA")
        component, element, decimal, release, reserved, terminator = text[3:9]
        require(reserved == " ", "Reserved UNA position")
        text = text[9:]
    chunks = split_released(text, terminator, release)
    require(not chunks[-1].strip(), "Unterminated trailing segment")
    segments = []
    for segment in chunks[:-1]:
        fields = split_released(segment.strip("\r\n"), element, release)
        segments.append([[unrelease(c, release) for c in split_released(f, component, release)] for f in fields])
    cursor = 0
    def take(tag):
        nonlocal cursor
        require(cursor < len(segments) and segments[cursor][0] == [tag], "Unexpected segment " + tag)
        value = segments[cursor]
        cursor += 1
        return value
    unb = take("UNB")
    require(unb[1] == ["UNOC", "3"], "UNOC profile")
    created = datetime.strptime("20" + unb[4][0] + unb[4][1], "%Y%m%d%H%M").strftime("%Y-%m-%dT%H:%M")
    messages = []
    while segments[cursor][0] == ["UNH"]:
        beginning = cursor
        unh = take("UNH")
        require(unh[2] == ["IFTMIN", "D", "01B", "UN"], "Message version")
        bgm, dtm, cnt = take("BGM"), take("DTM"), take("CNT")
        origin, destination, shipper, recipient = take("LOC"), take("LOC"), take("NAD"), take("NAD")
        require(bgm[1] == ["610"] and bgm[3] == ["9"], "Document function")
        require(dtm[1][0] == "137" and dtm[1][2] == "203", "Document date profile")
        require(cnt[1][0] == "11", "Count qualifier")
        require(origin[1] == ["9"] and destination[1] == ["11"], "Endpoint qualifiers")
        require(origin[2][1:] == ["", "3"] and destination[2][1:] == ["", "3"], "IATA agency")
        require(shipper[1] == ["CZ"] and recipient[1] == ["CN"], "Party qualifiers")
        require(1 <= len(shipper[4][0]) <= 35 and 1 <= len(recipient[4][0]) <= 35, "D.01B party-name width")
        goods = []
        while segments[cursor][0] == ["GID"]:
            gid, ftx, mea = take("GID"), take("FTX"), take("MEA")
            require(ftx[1] == ["AAA"] and mea[1] == ["AAE"] and mea[2] == ["G"] and mea[3][0] == "KGM", "Goods profile")
            goods.append({"number": int(gid[1][0]), "packages": int(gid[2][0]), "packaging": gid[2][1],
                          "description": ftx[4][0], "grossKg": mass(mea[3][1].replace(decimal, "."))})
        unt = take("UNT")
        require(int(unt[1][0]) == cursor - beginning and unt[2] == unh[1], "UNT count/reference")
        require(sum(g["packages"] for g in goods) == int(cnt[1][1]), "Package control total")
        messages.append({"reference": unh[1][0], "document": bgm[2][0],
                         "issued": datetime.strptime(dtm[1][1], "%Y%m%d%H%M").strftime("%Y-%m-%dT%H:%M"),
                         "origin": origin[2][0], "destination": destination[2][0],
                         "consignor": shipper[4][0], "consignee": recipient[4][0],
                         "declaredPackages": int(cnt[1][1]), "goods": goods})
    unz = take("UNZ")
    require(int(unz[1][0]) == len(messages) and unz[2] == unb[5] and cursor == len(segments), "UNZ count/reference")
    return {"profile": "air-freight-iftmin-01b-v1", "sender": unb[2][0], "recipient": unb[3][0],
            "controlReference": unb[5][0], "created": created, "messages": messages}


def load_reference():
    manifest = json.loads((ROOT / "data/source-manifest.json").read_text())
    raw = (ROOT / "data/airports.csv").read_bytes()
    require(len(raw) == manifest["bytes"] and hashlib.sha256(raw).hexdigest() == manifest["sha256"], "Public reference integrity")
    with (ROOT / "data/airports.csv").open(encoding="utf-8", newline="") as stream:
        rows = list(csv.DictReader(stream))
    require(len(rows) == manifest["rows"] and sum(r["iso_country"] == "CA" for r in rows) == manifest["canada_rows"], "Public reference counts")
    return manifest, rows


def verify(snapshot, experiment, source):
    manifest, airports = source
    by_iata = defaultdict(list)
    for airport in airports:
        by_iata[airport["iata_code"]].append(airport)
    require(len(snapshot["ReferenceVersion"]) == 1, "One reference version")
    require(snapshot["ReferenceVersion"][0]["SourceHash"] == manifest["sha256"], "SQL reference pin")
    require(snapshot["ReferenceVersion"][0]["AirportCount"] == len(airports), "SQL reference count")
    receipts = {r["Id"].lower(): r for r in snapshot["Receipts"]}
    interchanges = {r["Id"].lower(): r for r in snapshot["Interchanges"]}
    require(len(receipts) == len(snapshot["Receipts"]), "Duplicate receipt primary key")
    require(len({r["RequestKey"] for r in receipts.values()}) == len(receipts), "Duplicate request key")
    require(len(interchanges) == len(snapshot["Interchanges"]), "Duplicate interchange primary key")
    require(len({(r["Sender"], r["ControlReference"]) for r in interchanges.values()}) == len(interchanges), "Duplicate business key")
    shipments, goods, audits = defaultdict(list), defaultdict(list), defaultdict(list)
    for row in snapshot["Shipments"]:
        require(row["InterchangeId"].lower() in interchanges, "Orphan shipment")
        shipments[row["InterchangeId"].lower()].append(row)
    shipment_ids = {r["Id"].lower() for r in snapshot["Shipments"]}
    require(len(shipment_ids) == len(snapshot["Shipments"]), "Duplicate shipment primary key")
    for row in snapshot["Goods"]:
        require(row["ShipmentId"].lower() in shipment_ids, "Orphan goods")
        goods[row["ShipmentId"].lower()].append(row)
    for row in snapshot["Audit"]:
        require(row["ReceiptId"].lower() in receipts, "Orphan audit")
        audits[row["ReceiptId"].lower()].append(row)
    require(len({a["Sequence"] for a in snapshot["Audit"]}) == len(snapshot["Audit"]), "Duplicate audit sequence")
    canonical_by_id = {}
    for identity, receipt in receipts.items():
        raw = base64.b64decode(receipt["RawPayload"], validate=True)
        require(hashlib.sha256(raw).hexdigest() == receipt["WireHash"], "Raw wire hash")
        events = audits[identity]
        require(sum(e["Action"] == "ReceiptRecorded" for e in events) == 1, "Exactly one receipt audit")
        require(sum(e["Action"] == "ReviewAcknowledged" for e in events) == (receipt["ReviewState"] == "Acknowledged"), "Review audit cardinality")
        if receipt["CanonicalJson"] is not None:
            require(hashlib.sha256(receipt["CanonicalJson"].encode("utf-8")).hexdigest() == receipt["CanonicalHash"], "Canonical hash")
            canonical = json.loads(receipt["CanonicalJson"])
            oracle = parse_edi(raw) if receipt["Format"] == "edifact" else json.loads(raw)
            for message in oracle["messages"]:
                for item in message["goods"]:
                    item["grossKg"] = mass(item["grossKg"])
            require(canonical == oracle, "Wire-to-canonical independent semantic comparison")
            canonical_by_id[identity] = canonical
        if receipt["State"] == "Quarantined":
            require(receipt["InterchangeId"] is None and len(json.loads(receipt["DiagnosticsJson"])) > 0, "Quarantine effect boundary")
        else:
            require(receipt["State"] in {"Accepted", "Duplicate"}, "Known receipt state")
            interchange = interchanges[receipt["InterchangeId"].lower()]
            require(interchange["CanonicalHash"] == receipt["CanonicalHash"], "Receipt-to-interchange canonical identity")
            require(receipt["CanonicalJson"] is not None and not json.loads(receipt["DiagnosticsJson"]), "Accepted validation state")
    for identity, interchange in interchanges.items():
        accepted = receipts[interchange["SourceReceiptId"].lower()]
        require(accepted["State"] == "Accepted" and accepted["InterchangeId"].lower() == identity, "Accepted source relationship")
        require(sum(r["State"] == "Accepted" and (r["InterchangeId"] or "").lower() == identity for r in receipts.values()) == 1, "One accepted source")
        canonical = canonical_by_id[accepted["Id"].lower()]
        require([interchange[k] for k in ["Sender", "Recipient", "ControlReference"]] ==
                [canonical[k] for k in ["sender", "recipient", "controlReference"]], "Envelope SQL mapping")
        require(interchange["ReferenceHash"] == manifest["sha256"], "Interchange reference pin")
        require(interchange["CreatedLocal"][:16] == canonical["created"], "Envelope date mapping")
        sql_messages = sorted(shipments[identity], key=lambda r: r["Ordinal"])
        require(len(sql_messages) == len(canonical["messages"]), "Shipment cardinality")
        for ordinal, (row, message) in enumerate(zip(sql_messages, canonical["messages"])):
            require(row["Ordinal"] == ordinal, "Shipment ordinal")
            for sql_name, json_name in [("MessageReference", "reference"), ("Document", "document"), ("Consignor", "consignor"),
                                        ("Consignee", "consignee"), ("DeclaredPackages", "declaredPackages")]:
                require(row[sql_name] == message[json_name], "Shipment field " + sql_name)
            require(row["IssuedLocal"][:16] == message["issued"], "Shipment date")
            for column, code in [("OriginId", message["origin"]), ("DestinationId", message["destination"])]:
                require(len(by_iata[code]) == 1 and int(by_iata[code][0]["id"]) == row[column], "Independent airport key resolution")
                require(by_iata[code][0]["type"] in {"small_airport", "medium_airport", "large_airport"}, "Supported airport type")
            items = sorted(goods[row["Id"].lower()], key=lambda r: r["Ordinal"])
            require(len(items) == len(message["goods"]), "Goods cardinality")
            for item_index, (item, expected) in enumerate(zip(items, message["goods"])):
                require(item["Ordinal"] == item_index, "Goods ordinal")
                for column, key in [("ItemNumber", "number"), ("Packages", "packages"), ("Packaging", "packaging"), ("Description", "description")]:
                    require(item[column] == expected[key], "Goods field " + column)
                require(Decimal(str(item["GrossKg"])) == Decimal(expected["grossKg"]), "Exact decimal gross mass")
            require(sum(i["Packages"] for i in items) == row["DeclaredPackages"], "Relational package total")
    totals = experiment["final_totals"]
    for key, table in [("receipts", "Receipts"), ("interchanges", "Interchanges"), ("shipments", "Shipments"), ("goods", "Goods")]:
        require(totals[key] == len(snapshot[table]), "Recorded final control total " + key)
    require(totals["quarantined"] == sum(r["State"] == "Quarantined" for r in receipts.values()), "Quarantine total")
    require(totals["duplicates"] == sum(r["State"] == "Duplicate" for r in receipts.values()), "Duplicate total")
    require(totals["airports"] == len(airports) and totals["referenceHash"] == manifest["sha256"], "Reference final total")
    details = experiment["details"]
    same = details["same_key"]
    require(len(same) == 24 and len({r["body"]["id"] for r in same}) == 1 and sum(not r["body"]["replayed"] for r in same) == 1, "Concurrent request replay evidence")
    require(same[0]["body"]["id"].lower() in receipts, "Concurrent receipt exists")
    mixed = details["mixed_formats"]
    require(len(mixed) == 16 and Counter(r["body"]["receipt"]["state"] for r in mixed) == {"Accepted": 1, "Duplicate": 15}, "Mixed-format evidence")
    require(all(r["body"]["id"].lower() in receipts for r in mixed), "Mixed-format receipts exist")
    recovery = details["recovery"]
    require(recovery["actual_sql_lock_waiters"] == 8 and recovery["overflow_status"] == 429 and recovery["overflow_retry_after"] == "1", "Bounded ingress evidence")
    require(recovery["killed_exit_code"] == 137 and recovery["waiting_request_statuses"] == [503] * 8 and recovery["offline_request_status"] == 503, "Actual outage evidence")
    require(recovery["committed_before"] == recovery["committed_after_restart"], "Committed state survived process restart")
    require(recovery["uncommitted_visible_before"] == 0 and recovery["uncommitted_remaining_after"] == 0, "Uncommitted rollback evidence")
    require(recovery["marker"]["uncommittedReceiptId"].lower() not in receipts, "Rolled-back receipt absent")
    recovered_id = recovery["retry"]["body"]["id"].lower()
    require(recovered_id in receipts and receipts[recovered_id]["RequestKey"] == recovery["marker"]["key"], "Retry identity")
    require(recovery["retry_replay"]["body"]["id"].lower() == recovered_id and recovery["retry_replay"]["body"]["replayed"], "Post-recovery replay")
    require(details["review"]["statuses"].count(200) == 1 and details["review"]["statuses"].count(409) == 7, "Review race evidence")
    benchmark = details["benchmark"]
    require(len(benchmark["request_keys"]) == benchmark["interchanges"] and len(set(benchmark["request_keys"])) == benchmark["interchanges"], "Benchmark unique keys")
    by_key = {r["RequestKey"]: r for r in receipts.values()}
    require(all(by_key[key]["State"] == "Accepted" for key in benchmark["request_keys"]), "Benchmark persisted outcomes")
    require(benchmark["shipment_rows"] == sum(len(shipments[by_key[key]["InterchangeId"].lower()]) for key in benchmark["request_keys"]), "Benchmark exact effects")
    require(len(experiment["scenarios"]) == 6 and all(s["status"] == "passed" for s in experiment["scenarios"]), "Experiment completion")
    return {"public_reference_rows": len(airports), "receipts_verified": len(receipts), "interchanges_verified": len(interchanges),
            "shipment_rows_verified": len(snapshot["Shipments"]), "goods_rows_verified": len(snapshot["Goods"]),
            "raw_and_canonical_hashes": True, "independent_wire_projection": True, "recovery_invariants": True}


def verify_live_airports(source):
    manifest, rows = source
    actual = query("SELECT * FROM dbo.Airports ORDER BY Id FOR JSON PATH", decimals=True)
    require(len(actual) == len(rows), "Live airport count")
    by_id = {int(r["id"]): r for r in rows}
    fields = [("Ident", "ident"), ("AirportType", "type"), ("Name", "name"), ("Country", "iso_country"),
              ("Region", "iso_region"), ("Municipality", "municipality"), ("Iata", "iata_code"), ("Icao", "icao_code")]
    for airport in actual:
        expected = by_id[airport["Id"]]
        require(all(airport[a] == expected[b] for a, b in fields), "Live airport text projection")
        for sql, csv_column in [("Latitude", "latitude_deg"), ("Longitude", "longitude_deg")]:
            require(Decimal(airport[sql]) == Decimal(expected[csv_column]).quantize(Decimal("0.000000000000000001")), "Live airport coordinate projection")
    return {"rows_compared": len(actual), "fields_per_row": 11, "source_sha256": manifest["sha256"], "all_equal": True}


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--live-reference", action="store_true")
    args = parser.parse_args()
    source = load_reference()
    result = verify(json.loads((EVIDENCE / "database-snapshot.json").read_text(encoding="utf-8")),
                    json.loads((EVIDENCE / "experiment.json").read_text(encoding="utf-8")), source)
    if args.live_reference:
        result["live_sql_reference_comparison"] = verify_live_airports(source)
    result["verified_at_utc"] = datetime.now(timezone.utc).isoformat()
    write_json(EVIDENCE / "independent-verification.json", result)
    print(json.dumps(result))


if __name__ == "__main__":
    main()
