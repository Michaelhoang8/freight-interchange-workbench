"""Run the complete lab validation; all application subprocesses have bounded lifetimes."""
from __future__ import annotations
import argparse
import json
from pathlib import Path
import subprocess
import sys
import time
import urllib.request
import xml.etree.ElementTree as ET
import lab
from sql_evidence import write_json

ROOT = lab.ROOT


def run(command, **kwargs):
    print("+ " + " ".join(str(part) for part in command), flush=True)
    subprocess.run(command, cwd=ROOT, env=lab.environment(), check=True, **kwargs)


def main():
    parser = argparse.ArgumentParser()
    parser.add_argument("--capture", action="store_true")
    args = parser.parse_args()
    lab.start()
    run([sys.executable, "scripts/check_source.py"])
    for project in ["src/Freight.Web", "src/Freight.Tool", "tests/Freight.Tests", "tests/Freight.IntegrationTests"]:
        run([lab.dotnet(), "restore", project, "--locked-mode"])
    for project in ["src/Freight.Web", "src/Freight.Tool"]:
        run([lab.dotnet(), "build", project, "--no-restore"])
    run([sys.executable, "scripts/lab.py", "init"])
    results = {}
    namespace = {"t": "http://microsoft.com/schemas/VisualStudio/TeamTest/2010"}
    for project in ["Freight.Tests", "Freight.IntegrationTests"]:
        run([lab.dotnet(), "test", "tests/" + project, "--no-restore", "--logger", "trx;LogFileName=" + project + ".trx",
             "--results-directory", str(lab.RUNTIME / "test-results")])
        root = ET.parse(lab.RUNTIME / "test-results" / (project + ".trx")).getroot()
        counters = root.find("t:ResultSummary/t:Counters", namespace)
        assert counters is not None and int(counters.attrib["failed"]) == 0
        results[project] = {key: int(counters.attrib[key]) for key in ["total", "executed", "passed", "failed"]}
    write_json(ROOT / "docs/evidence/dotnet-checks.json", results)
    run([sys.executable, "tests/test_http_contract.py"])
    run([sys.executable, "scripts/experiment.py"])
    run([sys.executable, "scripts/verify_evidence.py", "--live-reference"])
    run([sys.executable, "tests/test_evidence_mutations.py"])
    env = lab.environment()
    log = (lab.RUNTIME / "browser-server.log").open("w", encoding="utf-8")
    server = subprocess.Popen([lab.dotnet(), str(ROOT / "src/Freight.Web/bin/Debug/net10.0/Freight.Web.dll")],
                              cwd=ROOT / "src/Freight.Web", env=env, stdout=log, stderr=subprocess.STDOUT)
    try:
        deadline = time.monotonic() + 30
        while True:
            try:
                with urllib.request.urlopen("http://127.0.0.1:8817/api/health", timeout=5) as response:
                    if response.status == 200:
                        break
            except OSError:
                if time.monotonic() >= deadline:
                    raise
                time.sleep(.1)
        browser_python = lab.RUNTIME / "browser-env" / ("Scripts/python.exe" if sys.platform == "win32" else "bin/python")
        run([str(browser_python) if browser_python.exists() else sys.executable, "scripts/browser_check.py"] +
            (["--capture"] if args.capture else []))
        if args.capture:
            run([str(browser_python) if browser_python.exists() else sys.executable, "scripts/convert_recording.py"])
    finally:
        server.terminate()
        server.wait(timeout=15)
        log.close()
    run([sys.executable, "scripts/seal_evidence.py", "--write"])
    print(json.dumps({"validation": "passed", "sql_container": "left running for inspection; use scripts/lab.py stop or remove"}))


if __name__ == "__main__":
    main()
