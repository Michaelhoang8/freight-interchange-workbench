"""Reproducible browser integration tests and genuine screenshots of the local Blazor app."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import re
import time
from playwright.sync_api import sync_playwright, expect

ROOT = Path(__file__).resolve().parents[1]


def main() -> None:
    parser = argparse.ArgumentParser()
    parser.add_argument("--url", default="http://127.0.0.1:8817")
    parser.add_argument("--capture", action="store_true")
    args = parser.parse_args()
    screenshots = ROOT / "docs/screenshots"
    screenshots.mkdir(parents=True, exist_ok=True)
    checks: list[str] = []
    errors: list[str] = []
    with sync_playwright() as p:
        browser = p.chromium.launch(slow_mo=85 if args.capture else 0)
        context = browser.new_context(viewport={"width": 1512, "height": 1040}, device_scale_factor=1,
                                      record_video_dir=str(ROOT / ".runtime/browser-video") if args.capture else None,
                                      record_video_size={"width": 1512, "height": 1040} if args.capture else None)
        page = context.new_page()
        page.on("pageerror", lambda error: errors.append(str(error)))
        page.goto(args.url, wait_until="networkidle")
        expect(page.locator(".shell")).to_have_attribute("data-interactive", "true", timeout=15_000)
        expect(page.get_by_role("heading", name="Interchange inspector")).to_be_visible()
        expect(page.locator(".verdict")).to_have_text("PASS")
        checks.append("Blazor initial profile validation")
        page.get_by_role("button", name=re.compile("Inspect LOC at byte")).first.click()
        expect(page.locator(".reference-match")).to_contain_text("Calgary International Airport")
        checks.append("Interactive segment selection updates decoded reference")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "interchange-inspector.png"), full_page=True)
        page.get_by_role("button", name=re.compile("Inspect FTX at byte")).first.click()
        expect(page.locator(".fields-table")).to_contain_text("SAMPLE'S PARTS + CAFÉ? TEST ONLY")
        checks.append("Released delimiters and Latin-1 decode displayed")
        page.get_by_role("button", name="Edit wire", exact=True).click()
        expect(page.get_by_label("Original ISO-8859-1 wire")).to_be_visible()
        page.get_by_role("button", name="Close editor", exact=True).click()
        checks.append("Wire editor opens and closes through Blazor")
        page.get_by_label("Fixture", exact=False).select_option("wrong-count.edi")
        expect(page.locator(".verdict")).to_have_text("HOLD")
        expect(page.locator(".diagnostic")).to_contain_text("UNT COUNT")
        page.locator(".diagnostic").click()
        expect(page.locator(".segment-code")).to_have_text("UNT")
        expect(page.locator(".wire-line.selected code")).to_have_text("+11+M1'")
        checks.append("Diagnostic selects offending wire segment")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "quarantine-diagnostic.png"), full_page=True)
        key = "browser:" + str(time.time_ns())
        page.get_by_label("Idempotency request key").fill(key)
        page.get_by_role("button", name="Record receipt", exact=True).click()
        expect(page.locator(".saved-state")).to_contain_text("Quarantined", timeout=15_000)
        checks.append("Quarantine persists through actual SQL")
        page.get_by_role("button", name="Record receipt", exact=True).click()
        expect(page.locator(".saved-state")).to_contain_text("replayed", timeout=15_000)
        checks.append("Same request key returns the durable receipt")
        page.get_by_role("link", name="Open receipt", exact=True).click()
        expect(page.get_by_role("heading", name="Quarantine review")).to_be_visible()
        page.get_by_label("Review note", exact=True).fill("LOCAL TEST: segment count inspected in browser verification.")
        page.get_by_role("button", name="Acknowledge this version").click()
        expect(page.locator(".review-section")).to_contain_text("Acknowledged", timeout=15_000)
        expect(page.locator(".audit-section")).to_contain_text("ReviewAcknowledged")
        checks.append("Review acknowledgement updates version and audit")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "reviewed-receipt.png"), full_page=True)
        page.get_by_role("link", name="Receipts", exact=True).first.click()
        expect(page.get_by_role("heading", name="Receipt ledger")).to_be_visible()
        page.get_by_role("button", name="Quarantined", exact=True).click()
        expect(page.locator("tbody tr").first).to_contain_text("Quarantined")
        checks.append("Receipt ledger filters actual stored outcomes")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "receipt-ledger.png"), full_page=True)
        page.get_by_role("link", name="Reference", exact=True).click()
        expect(page.get_by_role("heading", name="Calgary International Airport", exact=True)).to_be_visible()
        page.get_by_label("IATA code", exact=True).fill("YVR")
        page.get_by_role("button", name="Look up", exact=True).click()
        expect(page.get_by_role("heading", name="Vancouver International Airport", exact=True)).to_be_visible()
        checks.append("Reference query uses actual SQL stored procedure")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "airport-reference.png"), full_page=True)
        page.get_by_label("IATA code", exact=True).fill("QQQ")
        page.get_by_role("button", name="Look up", exact=True).click()
        expect(page.get_by_role("heading", name="No reference match")).to_be_visible()
        checks.append("Unknown reference has an explicit empty state")
        page.get_by_role("link", name="Evidence", exact=True).click()
        expect(page.get_by_role("heading", name="Acceptance boundary")).to_be_visible()
        checks.append("Evidence view renders")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "acceptance-boundary.png"), full_page=True)
        page.get_by_role("link", name="Inspect", exact=True).click()
        page.get_by_label("Fixture", exact=False).select_option("canonical.json")
        expect(page.locator(".verdict")).to_have_text("PASS")
        expect(page.locator(".pane-note")).to_contain_text("normalized EDI preview")
        checks.append("Canonical JSON has explicit preview-offset labeling")
        page.get_by_label("Fixture", exact=False).select_option("accepted.edi")
        page.get_by_role("button", name="Edit wire", exact=True).click()
        editor = page.get_by_label("Original ISO-8859-1 wire")
        original = editor.input_value()
        editor.fill(original.replace("FICTIONAL TEST PACKAGES", "<img src=x onerror=alert(1)>"))
        page.get_by_role("button", name="Inspect changes", exact=True).click()
        expect(page.locator(".verdict")).to_have_text("PASS")
        assert page.locator("img[src=x]").count() == 0
        checks.append("Wire text is rendered as text rather than HTML")
        page.get_by_role("button", name="Close editor", exact=True).click()
        page.set_viewport_size({"width": 390, "height": 844})
        assert page.evaluate("document.documentElement.scrollWidth <= window.innerWidth")
        checks.append("Mobile viewport has no document-level horizontal overflow")
        if args.capture:
            page.wait_for_timeout(1200)
            page.screenshot(path=str(screenshots / "mobile-inspector.png"), full_page=True)
        assert not errors, errors
        checks.append("No uncaught browser errors")
        video = page.video
        context.close()
        if args.capture and video:
            destination = ROOT / "docs/media"
            destination.mkdir(parents=True, exist_ok=True)
            video.save_as(str(destination / "operator-walkthrough.webm"))
        browser.close()
    result = {"url": args.url, "checks": len(checks), "passed": checks, "uncaught_errors": errors}
    (ROOT / "docs/evidence").mkdir(parents=True, exist_ok=True)
    (ROOT / "docs/evidence/browser-checks.json").write_text(json.dumps(result, indent=2) + "\n", encoding="utf-8")
    print(json.dumps({"browser_checks": len(checks), "uncaught_errors": len(errors), "captured": args.capture}))


if __name__ == "__main__":
    main()
