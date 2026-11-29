"""Actual HTTP contract tests against the compiled Kestrel/Blazor application and SQL."""
from __future__ import annotations
import http.client
import json
from pathlib import Path
import subprocess
import sys
import time
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
import lab
from sql_evidence import write_json


class HttpContract(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.port = 8819
        env = lab.environment()
        env["FREIGHT_PORT"] = str(cls.port)
        cls.log = (lab.RUNTIME / "http-tests.log").open("w", encoding="utf-8")
        cls.server = subprocess.Popen([lab.dotnet(), str(ROOT / "src/Freight.Web/bin/Debug/net10.0/Freight.Web.dll")],
                                     cwd=ROOT / "src/Freight.Web", env=env, stdout=cls.log, stderr=subprocess.STDOUT)
        deadline = time.monotonic() + 40
        while time.monotonic() < deadline:
            try:
                if cls.send("GET", "/api/health")[0] == 200:
                    return
            except OSError:
                pass
            time.sleep(.1)
        cls.tearDownClass()
        raise AssertionError("SQL-backed HTTP readiness failed")

    @classmethod
    def tearDownClass(cls):
        cls.server.terminate()
        cls.server.wait(timeout=15)
        cls.log.close()

    @classmethod
    def send(cls, method, path, body=None, headers=None):
        connection = http.client.HTTPConnection("127.0.0.1", cls.port, timeout=15)
        try:
            connection.putrequest(method, path, skip_host=True)
            pairs = headers if headers is not None else [("Content-Type", "application/edifact"), ("X-Freight-Command", "1")]
            if not any(k.lower() == "host" for k, _ in pairs):
                connection.putheader("Host", f"127.0.0.1:{cls.port}")
            for key, value in pairs:
                connection.putheader(key, value)
            if body is not None:
                connection.putheader("Content-Length", str(len(body)))
            connection.endheaders(body)
            response = connection.getresponse()
            return response.status, response.read(), dict(response.headers)
        finally:
            connection.close()

    def test_static_framework_and_security_headers(self):
        status, raw, headers = self.send("GET", "/_framework/blazor.web.js")
        self.assertEqual(200, status)
        self.assertGreater(len(raw), 100_000)
        self.assertIn("script-src 'self'", headers["Content-Security-Policy"])
        self.assertEqual("nosniff", headers["X-Content-Type-Options"])

    def test_host_and_origin_fail_closed(self):
        self.assertEqual(403, self.send("GET", "/api/health", headers=[("Host", "attacker.invalid")])[0])
        self.assertEqual(403, self.send("GET", "/api/health", headers=[("Origin", "https://attacker.invalid")])[0])
        self.assertEqual(403, self.send("GET", "/api/health", headers=[("Origin", "null")])[0])

    def test_command_header_is_explicit_and_single(self):
        body = (ROOT / "data/fixtures/accepted.edi").read_bytes()
        self.assertEqual(403, self.send("POST", "/api/inspect", body, [("Content-Type", "application/edifact")])[0])
        self.assertEqual(403, self.send("POST", "/api/inspect", body, [("X-Freight-Command", "1"), ("X-Freight-Command", "1"), ("Content-Type", "application/edifact")])[0])

    def test_no_query_parameters_or_unknown_content_types(self):
        self.assertEqual(400, self.send("GET", "/api/receipts?limit=100000")[0])
        self.assertEqual(400, self.send("POST", "/api/inspect?profile=anything", b"")[0])
        self.assertEqual(415, self.send("POST", "/api/inspect", b"{}", [("X-Freight-Command", "1"), ("Content-Type", "application/json")])[0])

    def test_body_bound_and_missing_key(self):
        self.assertEqual(413, self.send("POST", "/api/inspect", b"x" * 131073)[0])
        self.assertEqual(400, self.send("POST", "/api/receipts", b"")[0])

    def test_duplicate_keys_and_invalid_key_rejected(self):
        common = [("X-Freight-Command", "1"), ("Content-Type", "application/edifact")]
        body = (ROOT / "data/fixtures/accepted.edi").read_bytes()
        self.assertEqual(400, self.send("POST", "/api/receipts", body, common + [("Idempotency-Key", "one"), ("Idempotency-Key", "two")])[0])
        self.assertEqual(400, self.send("POST", "/api/receipts", body, common + [("Idempotency-Key", "not a key")])[0])

    def test_json_rejects_duplicate_unknown_null_and_malformed_fields(self):
        common = [("X-Freight-Command", "1"), ("Content-Type", "application/vnd.freight+json")]
        original = json.loads((ROOT / "data/fixtures/canonical.json").read_bytes())
        specimens = [b"null", b"{", b'{"profile":"x","profile":"y"}', b"\xff"]
        for field, value in [("messages", None), ("unexpected", 1), ("sender", 45)]:
            specimens.append(json.dumps(original | {field: value}).encode())
        for body in specimens:
            status, encoded, _ = self.send("POST", "/api/inspect", body, common)
            self.assertEqual(200, status)
            result = json.loads(encoded)
            self.assertFalse(result["valid"])
            self.assertGreater(len(result["diagnostics"]), 0)

    def test_json_and_edi_have_equal_semantics_and_distinct_wire_identity(self):
        edi = self.send("POST", "/api/inspect", (ROOT / "data/fixtures/accepted.edi").read_bytes())
        js = self.send("POST", "/api/inspect", (ROOT / "data/fixtures/canonical.json").read_bytes(),
                       [("X-Freight-Command", "1"), ("Content-Type", "application/vnd.freight+json")])
        left, right = json.loads(edi[1]), json.loads(js[1])
        self.assertTrue(left["valid"] and right["valid"])
        self.assertEqual(left["interchange"], right["interchange"])
        self.assertEqual(left["canonicalSha256"], right["canonicalSha256"])
        self.assertNotEqual(left["wireSha256"], right["wireSha256"])
        self.assertIn("CAFÉ", right["ediPreview"])

    def test_quarantine_raw_download_and_review_shape(self):
        body = (ROOT / "data/fixtures/wrong-count.edi").read_bytes()
        status, payload, _ = self.send("POST", "/api/receipts", body,
            [("X-Freight-Command", "1"), ("Content-Type", "application/edifact"), ("Idempotency-Key", "http:" + str(time.time_ns()))])
        self.assertEqual(201, status)
        saved = json.loads(payload)
        self.assertEqual("Quarantined", saved["receipt"]["state"])
        path = "/api/receipts/" + saved["id"]
        downloaded = self.send("GET", path + "/raw")
        self.assertEqual(body, downloaded[1])
        review = {"version": saved["receipt"]["version"], "actor": "LOCAL_TEST_HTTP", "note": "test"}
        for invalid in [review | {"extra": "bad"}, review | {"version": 123}, {"version": review["version"]}, []]:
            result = self.send("POST", path + "/acknowledge", json.dumps(invalid).encode(),
                               [("X-Freight-Command", "1"), ("Content-Type", "application/json")])
            self.assertEqual(400, result[0])
        again = json.loads(self.send("GET", path)[1])
        self.assertEqual("Unreviewed", again["receipt"]["reviewState"])

    def test_airport_lookup_is_exact_and_unknown_is_empty(self):
        result = self.send("GET", "/api/airports/YYC")
        self.assertEqual(200, result[0])
        self.assertEqual("Calgary International Airport", json.loads(result[1])[0]["name"])
        self.assertEqual([], json.loads(self.send("GET", "/api/airports/QQQ")[1]))
        self.assertEqual(400, self.send("GET", "/api/airports/yyc")[0])


if __name__ == "__main__":
    result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(HttpContract))
    if result.wasSuccessful():
        write_json(ROOT / "docs/evidence/http-checks.json", {"actual_http_tests": result.testsRun, "failures": 0, "skipped": 0})
    raise SystemExit(0 if result.wasSuccessful() else 1)
