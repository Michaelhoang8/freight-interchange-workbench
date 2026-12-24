"""The offline oracle must reject corruption, even if a summary claims success."""
import copy
import json
from pathlib import Path
import sys
import unittest

ROOT = Path(__file__).resolve().parents[1]
sys.path.insert(0, str(ROOT / "scripts"))
from verify_evidence import verify, load_reference
from sql_evidence import write_json


class EvidenceMutations(unittest.TestCase):
    @classmethod
    def setUpClass(cls):
        cls.snapshot = json.loads((ROOT / "docs/evidence/database-snapshot.json").read_text(encoding="utf-8"))
        cls.experiment = json.loads((ROOT / "docs/evidence/experiment.json").read_text(encoding="utf-8"))
        cls.source = load_reference()

    def test_unmodified_bundle_passes(self):
        self.assertGreater(verify(self.snapshot, self.experiment, self.source)["receipts_verified"], 0)

    def reject(self, change):
        snapshot, experiment = copy.deepcopy(self.snapshot), copy.deepcopy(self.experiment)
        change(snapshot, experiment)
        with self.assertRaises((ValueError, KeyError)):
            verify(snapshot, experiment, self.source)

    def test_wire_hash(self):
        self.reject(lambda s, e: s["Receipts"][0].update(WireHash="0" * 64))

    def test_canonical_mutation(self):
        def change(s, e):
            row = next(r for r in s["Receipts"] if r["CanonicalJson"])
            row["CanonicalJson"] = row["CanonicalJson"].replace("LOCAL_TEST_A", "LOCAL_TEST_X")
        self.reject(change)

    def test_wrong_airport_projection(self):
        self.reject(lambda s, e: s["Shipments"][0].update(OriginId=1))

    def test_wrong_decimal_mass(self):
        self.reject(lambda s, e: s["Goods"][0].update(GrossKg=12.345))

    def test_missing_shipment(self):
        self.reject(lambda s, e: s["Shipments"].pop())

    def test_duplicate_request_key(self):
        self.reject(lambda s, e: s["Receipts"][1].update(RequestKey=s["Receipts"][0]["RequestKey"]))

    def test_missing_audit(self):
        self.reject(lambda s, e: s["Audit"].clear())

    def test_reference_hash(self):
        self.reject(lambda s, e: s["ReferenceVersion"][0].update(SourceHash="f" * 64))

    def test_outage_returned_success(self):
        self.reject(lambda s, e: e["details"]["recovery"].update(offline_request_status=201))

    def test_uncommitted_row_visible(self):
        self.reject(lambda s, e: e["details"]["recovery"].update(uncommitted_remaining_after=1))

    def test_committed_state_lost(self):
        self.reject(lambda s, e: e["details"]["recovery"]["committed_after_restart"].update(receipts=0))

    def test_backpressure_not_exercised(self):
        self.reject(lambda s, e: e["details"]["recovery"].update(actual_sql_lock_waiters=0))

    def test_review_race_has_two_winners(self):
        self.reject(lambda s, e: e["details"]["review"].update(statuses=[200, 200] + [409] * 6))

    def test_benchmark_count_inflated(self):
        self.reject(lambda s, e: e["details"]["benchmark"].update(interchanges=99999))


if __name__ == "__main__":
    result = unittest.TextTestRunner(verbosity=2).run(unittest.defaultTestLoader.loadTestsFromTestCase(EvidenceMutations))
    if result.wasSuccessful():
        write_json(ROOT / "docs/evidence/mutation-checks.json", {"tests": result.testsRun, "corruptions_rejected": result.testsRun - 1, "failures": 0})
    raise SystemExit(0 if result.wasSuccessful() else 1)
