# Runbook

Use a disposable local Docker engine with Linux containers, x64, at least 3 GiB available container memory and several GiB of disk. The lab allocates one uniquely named, labelled SQL Server Developer container and one labelled volume, with two CPUs and a 3 GiB container limit. Its SQL internal memory target is 2,048 MiB. It never changes a global Docker context.

## First run

Install the .NET SDK 10.0.404 or run the optional vendor-hash-verified local bootstrap:

~~~text
python scripts/bootstrap_dotnet.py
python scripts/lab.py start
python scripts/lab.py init
python scripts/lab.py serve
~~~

Open http://127.0.0.1:8817. The server binds loopback only. LocalLab enables the build's static web assets so Blazor's actual JavaScript runtime is served. The browser test waits for a completed interactive render, rather than testing only prerendered HTML.

Generated passwords and connection strings are stored in .runtime/lab.json and .runtime/sql.env. Do not publish those files. No existing SQL instance is used. The source CSV is committed; normal runs need no data download. To restore the exact frozen CSV, run:

~~~text
python scripts/check_source.py --download
~~~

The publisher URL contains the pinned commit; the downloaded byte count and SHA-256 must match before it replaces the local file.

## Reproduce all evidence

Stop the interactive server first. On Windows:

~~~text
python -m venv .runtime/browser-env
.runtime/browser-env/Scripts/python.exe -m pip install -r requirements-browser.txt
.runtime/browser-env/Scripts/python.exe -m playwright install chromium
python scripts/validate.py --capture
~~~

On Linux:

~~~text
python -m venv .runtime/browser-env
.runtime/browser-env/bin/python -m pip install -r requirements-browser.txt
.runtime/browser-env/bin/python -m playwright install --with-deps chromium
python scripts/validate.py --capture
~~~

Validation restores locked NuGet dependencies, builds, initializes SQL, runs C# unit and real SQL tests, exercises actual HTTP, kills/restarts the owned SQL process, runs the independent oracle and corruption tests, then drives Blazor and saves pictures and a recording in `.runtime`. All application subprocesses stop when their tests finish; the SQL container remains available until explicitly stopped.

Tests require actual SQL. An unavailable engine is a failure, never a skip or an in-memory substitution. Tests add clearly named fictional records. Repeated complete runs accumulate records; experiment baselines and final totals describe the exact run. For a fresh database, remove and recreate only the owned lab resources.

Individual checks:

~~~text
python scripts/lab.py test
python tests/test_http_contract.py
python scripts/experiment.py
python scripts/verify_evidence.py --live-reference
python tests/test_evidence_mutations.py
~~~

The experiment requires compiled Web and Tool binaries. The full validation command builds them. Local bootstrap installations use .runtime/dotnet/dotnet.exe on Windows or .runtime/dotnet/dotnet on Linux for direct SDK commands.

## HTTP contract

The API accepts no query parameters. POST commands require exactly one X-Freight-Command: 1 header. Ingest and inspect use exactly application/edifact or application/vnd.freight+json; no implicit format guessing. Request keys are 1–80 ASCII letters, digits, underscores, dots, colons or hyphens.

~~~text
curl.exe --fail-with-body http://127.0.0.1:8817/api/inspect -H "X-Freight-Command: 1" -H "Content-Type: application/edifact" --data-binary "@data/fixtures/accepted.edi"
curl.exe --fail-with-body http://127.0.0.1:8817/api/receipts -H "X-Freight-Command: 1" -H "Content-Type: application/edifact" -H "Idempotency-Key: LOCAL_TEST:manual:1" --data-binary "@data/fixtures/accepted.edi"
~~~

On Linux use curl instead of curl.exe. These are single-line commands.

| Route | Behavior |
|---|---|
| POST /api/inspect | Parses without writing; a rejected profile returns 200 with valid=false and diagnostics |
| POST /api/receipts | 201 new receipt, 200 request replay; inspect receipt.state for Accepted, Duplicate or Quarantined |
| GET /api/receipts | Latest 100 receipt summaries |
| GET /api/receipts/{uuid} | Receipt, canonical content, diagnostics and audit from one snapshot |
| GET /api/receipts/{uuid}/raw | Exact original bytes |
| POST /api/receipts/{uuid}/acknowledge | application/json object with version, actor, note; local actor starts LOCAL_TEST_ |
| GET /api/airports/YYC | Actual indexed SQL reference lookup |
| GET /api/health | SQL-backed readiness and control totals |
| GET /api/source | Pinned public-source manifest |
| GET /api/evidence | Saved measured experiment, or 404 before a run |

400 means invalid command shape/key, 403 means Host/Origin/command-header rejection, 409 means conflicting request content or stale review version, 413 means oversized body, 415 means unsupported media type, 429 means all ingestion permits occupied, and 503 means storage unavailable. A 201 Quarantined receipt is durable rejection evidence, not shipment acceptance.

## Process-kill experiment

The explicit Tool CLI holds an outer SQL transaction after the normal procedure inserts its rows. Its marker says OPEN_UNCOMMITTED and includes the SQL session ID. This marker is not an acceptance acknowledgement.

The experiment proves those rows are invisible, launches eight HTTP calls waiting on the held request lock, observes the actual APPLICATION lock queue in SQL, and confirms a ninth request receives 429. It validates the container ownership label before SIGKILL. Eight waiting HTTP calls and another call while SQL is down return 503.

Restart uses the same named volume and explicitly pinned loopback port. The experiment checks committed totals, proves the held receipt is absent, retries the interrupted request, and repeats it to verify replay. It is a database process failure drill, not host power-loss, controller-cache or disaster-recovery testing.

## Cleanup and troubleshooting

~~~text
python scripts/lab.py status
python scripts/lab.py stop
python scripts/lab.py start
python scripts/lab.py remove
~~~

Stop retains data. Remove checks both resource labels before deleting this lab's container and volume. No other containers are stopped. If an initial SQL startup exceeds 120 seconds, inspect the owned container logs and available memory. If the schema/source hash differs, investigate the change; recreate the disposable lab deliberately rather than bypassing the mismatch.

Ports 8817–8819 are used for UI, experiment and HTTP tests. If occupied, stop the relevant lab process or select another experiment port. The SQL port is chosen once and explicitly published so restart preserves the connection endpoint.
