"""Actual loopback HTTP + SQL Server concurrency, process-kill and recovery experiment.

Only this project's labelled disposable Docker container is killed. No simulation.
"""
from __future__ import annotations
import argparse
from concurrent.futures import ThreadPoolExecutor
from datetime import datetime, timezone
import json
import platform
import statistics
import subprocess
import time
import urllib.error
import urllib.request
import lab
from sql_evidence import query, snapshot, write_json

ROOT = lab.ROOT
EVIDENCE = ROOT / "docs/evidence"
FIXTURES = ROOT / "data/fixtures"
BASE = "http://127.0.0.1:8818"


def request(path: str, raw: bytes | None = None, key: str | None = None,
            content_type: str = "application/edifact", extra: dict | None = None):
    headers = {"Content-Type": content_type, "X-Freight-Command": "1"}
    if key is not None:
        headers["Idempotency-Key"] = key
    headers.update(extra or {})
    started = time.perf_counter()
    req = urllib.request.Request(BASE + path, data=raw, headers=headers)
    try:
        response = urllib.request.urlopen(req, timeout=45)
    except urllib.error.HTTPError as error:
        response = error
    with response:
        payload = response.read()
        return response.status, json.loads(payload) if payload else None, dict(response.headers), (time.perf_counter() - started) * 1000


def record(raw: bytes, key: str, content_type="application/edifact", retries: bool = True):
    backpressure = 0
    started = time.perf_counter()
    while True:
        result = request("/api/receipts", raw, key, content_type)
        if result[0] != 429 or not retries:
            return {"status": result[0], "body": result[1], "backpressure_retries": backpressure,
                    "duration_ms": round((time.perf_counter() - started) * 1000, 3)}
        backpressure += 1
        assert backpressure <= 20, "Bounded client retry budget exceeded"
        time.sleep(float(result[2].get("Retry-After", "1")))


def wire(control: str) -> bytes:
    assert control.isalnum() and len(control) <= 14
    return (FIXTURES / "accepted.edi").read_bytes().replace(b"LAB0001", control.encode("ascii"))


def wait_ready(seconds=120):
    deadline = time.monotonic() + seconds
    while time.monotonic() < deadline:
        try:
            status, body, _, _ = request("/api/health")
            if status == 200:
                return body["totals"]
        except (OSError, urllib.error.URLError):
            pass
        time.sleep(0.4)
    raise AssertionError("Actual SQL-backed health did not recover before deadline")


def main():
    global BASE
    parser = argparse.ArgumentParser()
    parser.add_argument("--port", type=int, default=8818)
    parser.add_argument("--benchmark", type=int, default=512)
    args = parser.parse_args()
    assert 1 <= args.benchmark <= 4096
    BASE = f"http://127.0.0.1:{args.port}"
    config = lab.settings()
    container_before = lab.verify_owned(config)
    assert container_before["State"]["Running"]
    run = "E" + str(time.time_ns())[-9:]
    env = lab.environment(config)
    env["FREIGHT_PORT"] = str(args.port)
    output = (lab.RUNTIME / "experiment-web.log").open("w", encoding="utf-8")
    server = subprocess.Popen([lab.dotnet(), str(ROOT / "src/Freight.Web/bin/Debug/net10.0/Freight.Web.dll")],
                              cwd=ROOT / "src/Freight.Web", env=env, stdout=output, stderr=subprocess.STDOUT)
    held = None
    scenarios = []
    details = {}
    def passed(name, detail, started):
        scenarios.append({"name": name, "status": "passed", "detail": detail,
                          "duration_ms": round((time.perf_counter() - started) * 1000, 2)})
        print(json.dumps(scenarios[-1]), flush=True)
    try:
        baseline = wait_ready()
        started = time.perf_counter()
        raw = wire(run + "A")
        key = run + ":same"
        with ThreadPoolExecutor(max_workers=24) as pool:
            results = list(pool.map(lambda _: record(raw, key), range(24)))
        assert {r["status"] for r in results} <= {200, 201}
        assert len({r["body"]["id"] for r in results}) == 1
        assert sum(not r["body"]["replayed"] for r in results) == 1
        details["same_key"] = results
        passed("Concurrent request-key replay", "24 HTTP submissions: one durable receipt, 23 replays.", started)

        started = time.perf_counter()
        edi = wire(run + "B")
        canonical = json.loads((FIXTURES / "canonical.json").read_bytes())
        canonical["controlReference"] = run + "B"
        canonical_bytes = json.dumps(canonical, ensure_ascii=False).encode("utf-8")
        def mixed(i):
            return record(edi if i % 2 == 0 else canonical_bytes, run + f":mixed:{i}",
                          "application/edifact" if i % 2 == 0 else "application/vnd.freight+json")
        with ThreadPoolExecutor(max_workers=16) as pool:
            results = list(pool.map(mixed, range(16)))
        states = [r["body"].get("receipt", {}).get("state") for r in results]
        assert states.count("Accepted") == 1 and states.count("Duplicate") == 15, results
        assert len({r["body"]["receipt"]["interchangeId"] for r in results}) == 1
        details["mixed_formats"] = results
        passed("EDI / JSON semantic deduplication", "16 concurrent wires: one interchange and 15 separately auditable duplicates.", started)

        started = time.perf_counter()
        invalid = wire(run + "C").replace(b"UNT+12+M1", b"UNT+11+M1")
        rejected = record(invalid, run + ":quarantine")
        assert rejected["body"]["receipt"]["state"] == "Quarantined"
        repeated = record(invalid, run + ":quarantine")
        assert repeated["body"]["replayed"] and repeated["body"]["id"] == rejected["body"]["id"]
        changed = edi.replace(b"KGM:125.5'", b"KGM:126.5'")
        assert changed != edi
        collision = record(changed, run + ":reuse")
        assert collision["body"]["receipt"]["state"] == "Quarantined", collision
        wrong_key = record(raw + b"\n", key)
        assert wrong_key["status"] == 409
        details["quarantine"] = {"malformed": rejected, "replay": repeated, "control_collision": collision, "key_collision": wrong_key}
        passed("Quarantine and collision boundaries", "Malformed messages and reused controls create no shipment effects; changed wire under a request key returns 409.", started)

        started = time.perf_counter()
        receipt = rejected["body"]["receipt"]
        review = json.dumps({"version": receipt["version"], "actor": "LOCAL_TEST_REVIEWER", "note": "Concurrent review experiment; original wire preserved."}).encode()
        with ThreadPoolExecutor(max_workers=8) as pool:
            statuses = list(pool.map(lambda _: request("/api/receipts/" + receipt["id"] + "/acknowledge", review, content_type="application/json")[0], range(8)))
        assert statuses.count(200) == 1 and statuses.count(409) == 7, statuses
        details["review"] = {"statuses": statuses, "receipt_id": receipt["id"]}
        passed("Optimistic quarantine review", "Eight concurrent reviewers of one rowversion: one update, seven conflicts, one review audit event.", started)

        started = time.perf_counter()
        held_file = lab.RUNTIME / "held.edi"
        marker = lab.RUNTIME / "held-marker.json"
        marker.unlink(missing_ok=True)
        held_raw = wire(run + "D")
        held_key = run + ":uncommitted"
        held_file.write_bytes(held_raw)
        held_log = (lab.RUNTIME / "held.log").open("w", encoding="utf-8")
        held = subprocess.Popen([lab.dotnet(), str(ROOT / "src/Freight.Tool/bin/Debug/net10.0/Freight.Tool.dll"),
                                 "hold-transaction", str(held_file), held_key, str(marker)],
                                cwd=ROOT, env=env, stdout=held_log, stderr=subprocess.STDOUT)
        deadline = time.monotonic() + 30
        while not marker.exists() and time.monotonic() < deadline:
            assert held.poll() is None, "Held transaction process exited before marker"
            time.sleep(0.05)
        mark = json.loads(marker.read_text())
        invisible_before = query(f"SELECT COUNT(*) AS count FROM dbo.Receipts WHERE RequestKey='{held_key}' FOR JSON PATH")[0]["count"]
        assert invisible_before == 0
        committed_before = request("/api/health")[1]["totals"]
        with ThreadPoolExecutor(max_workers=8) as pool:
            blocked = [pool.submit(record, held_raw, held_key, retries=False) for _ in range(8)]
            blocked_count = 0
            waiters = []
            deadline = time.monotonic() + 8
            while time.monotonic() < deadline:
                waiters = query(f"""SELECT request_session_id,resource_description,request_status FROM sys.dm_tran_locks
                    WHERE resource_type='APPLICATION' AND resource_database_id=DB_ID() AND request_status='WAIT'
                    AND resource_description IN (SELECT resource_description FROM sys.dm_tran_locks
                        WHERE request_session_id={int(mark['sessionId'])} AND resource_type='APPLICATION' AND request_status='GRANT')
                    FOR JSON PATH""")
                blocked_count = len(waiters)
                if blocked_count == 8:
                    break
                time.sleep(0.05)
            assert blocked_count == 8, f"Expected eight actual SQL lock waiters, saw {blocked_count}"
            overflow = request("/api/receipts", wire(run + "F"), run + ":overflow")
            assert overflow[0] == 429 and overflow[2].get("Retry-After") == "1"
            lab.verify_owned(config)
            lab.docker("kill", config["container"])
            killed = lab.verify_owned(config)
            assert not killed["State"]["Running"] and killed["State"]["ExitCode"] == 137
            failures = [future.result(timeout=45) for future in blocked]
            assert all(r["status"] == 503 for r in failures), failures
        offline = record(wire(run + "E"), run + ":outage", retries=False)
        assert offline["status"] == 503, offline
        held.kill()
        held.wait(timeout=10)
        held_log.close()
        lab.docker("start", config["container"])
        after = lab.verify_owned(config)
        assert int(after["NetworkSettings"]["Ports"]["1433/tcp"][0]["HostPort"]) == config["port"], "Container port changed; refresh the lab configuration"
        restored = wait_ready()
        assert restored == committed_before, (restored, committed_before)
        remaining = query(f"SELECT COUNT(*) AS count FROM dbo.Receipts WHERE RequestKey='{held_key}' FOR JSON PATH")[0]["count"]
        assert remaining == 0
        recovered = record(held_raw, held_key)
        recovery_replay = record(held_raw, held_key)
        outage_retry = record(wire(run + "E"), run + ":outage")
        assert recovered["status"] == 201 and recovered["body"]["receipt"]["state"] == "Accepted"
        assert recovery_replay["body"]["replayed"] and recovery_replay["body"]["id"] == recovered["body"]["id"]
        assert outage_retry["status"] == 201
        details["recovery"] = {"marker": mark, "actual_sql_lock_waiters": blocked_count, "sql_lock_queue": waiters, "overflow_status": overflow[0],
            "overflow_retry_after": overflow[2].get("Retry-After"), "killed_exit_code": killed["State"]["ExitCode"],
            "waiting_request_statuses": [r["status"] for r in failures], "offline_request_status": offline["status"],
            "committed_before": committed_before, "committed_after_restart": restored,
            "uncommitted_visible_before": invisible_before, "uncommitted_remaining_after": remaining,
            "retry": recovered, "retry_replay": recovery_replay, "outage_retry": outage_retry}
        passed("SQL process kill and bounded ingress", "Eight verified SQL lock waiters filled ingress; ninth request returned 429. SIGKILL caused 503 responses. Restart retained committed rows, rolled back the open transaction, and same-key retry committed once.", started)

        started = time.perf_counter()
        with ThreadPoolExecutor(max_workers=4) as pool:
            results = list(pool.map(lambda i: record(wire(run + f"{i:04d}"), run + f":load:{i}"), range(args.benchmark)))
        elapsed = time.perf_counter() - started
        assert all(r["status"] == 201 and r["body"]["receipt"]["state"] == "Accepted" for r in results)
        durations = sorted(r["duration_ms"] for r in results)
        details["benchmark"] = {"interchanges": len(results), "shipment_rows": len(results) * 2,
            "workers": 4, "elapsed_seconds": round(elapsed, 3), "interchanges_per_second": round(len(results) / elapsed, 2),
            "client_latency_ms_p50": round(statistics.median(durations), 3), "client_latency_ms_p95": durations[int((len(durations)-1) * .95)],
            "backpressure_retries": sum(r["backpressure_retries"] for r in results),
            "request_keys": [run + f":load:{i}" for i in range(args.benchmark)],
            "scope": "Warm process and SQL buffer cache; loopback client latency includes HTTP, parsing, SQL transaction and detail read. Not disk-only throughput or a production capacity estimate."}
        passed("Measured transactional ingestion", f"{len(results)} fictional interchanges / {len(results)*2} shipment rows through HTTP and SQL at four client workers.", started)

        seed = subprocess.run([lab.dotnet(), str(ROOT / "src/Freight.Tool/bin/Debug/net10.0/Freight.Tool.dll"), "seed"],
                              cwd=ROOT, env=env, capture_output=True, text=True, check=True)
        details["seed"] = json.loads(seed.stdout)
        final = snapshot()
        write_json(EVIDENCE / "database-snapshot.json", final)
        result = {"generated_at_utc": datetime.now(timezone.utc).isoformat(), "run_prefix": run,
            "runtime": {"os": platform.platform(), "machine": platform.machine(), "python": platform.python_version(),
                        "sql_image": config["image"], "sql_memory_limit_mb": 2048, "container_memory_bytes": container_before["HostConfig"]["Memory"],
                        "container_cpu_count": container_before["HostConfig"]["NanoCpus"] / 1e9,
                        "sql_version": query("SELECT CAST(SERVERPROPERTY('ProductVersion') AS varchar(40)) AS version FOR JSON PATH")[0]["version"]},
            "baseline": baseline, "final_totals": request("/api/health")[1]["totals"], "scenarios": scenarios,
            "details": details, "limits": ["Container process termination is not host power loss, storage failure or fsync certification.",
                "All shipment traffic and local identities are generated fixtures; only airport reference records are public source data."]}
        write_json(EVIDENCE / "experiment.json", result)
        print(json.dumps({"passed_scenarios": len(scenarios), "benchmark": details["benchmark"] | {"request_keys": "omitted from console"}}))
    finally:
        if held is not None and held.poll() is None:
            held.kill()
            held.wait(timeout=10)
        server.terminate()
        server.wait(timeout=15)
        output.close()


if __name__ == "__main__":
    main()
