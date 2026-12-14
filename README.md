# Freight interchange workbench

C#/.NET, Blazor and SQL Server integration lab for inspecting transport instructions, preserving rejected messages, and accepting valid interchanges without duplicate shipment effects.

![A freight message decoded segment by segment, with the airport lookup and validation checks](docs/screenshots/readme-hero.png)

<sub>[Full screen](docs/screenshots/interchange-inspector.png)</sub>

The inspector shows the original wire, byte offsets, decoded fields and reference matches together. Selecting a diagnostic jumps to the offending segment. Accepted receipts, duplicates and quarantined wires remain separately auditable; acknowledging a quarantine never silently accepts it.

**Real reference, fictional traffic.** The repository includes a checksum-pinned OurAirports snapshot: **86,402 airport records, including 3,369 Canadian records**. Every shipment, sender, recipient, goods description and load-test message is a generated fixture. Airport codes do not establish cargo service or actual transport activity.

## What runs

- Incremental ISO-8859-1 lexer with UNA separators, release characters, bounded parsing, original byte offsets and deterministic malformed-input diagnostics.
- A deliberately restricted **IFTMIN D.01B partner profile**, plus canonical JSON through the same validation path. This is not a general EDIFACT translator or a certified carrier integration.
- Actual SQL Server Developer stored procedures: atomic receipt/shipment/goods/audit writes, request-key replay, semantic deduplication across wire formats, source-version pinning and rowversion-based review.
- Actual interactive Blazor screens for message inspection, quarantine review, receipt history, SQL airport lookup and failure evidence.
- An independent Python oracle that reconstructs message meaning from original bytes and compares it with the persisted SQL projection.

## Evidence

The checked-in [experiment](docs/evidence/experiment.json) ran against a local SQL Server container. The [database snapshot](docs/evidence/database-snapshot.json) contains the fictional receipt and relational rows used by the verifier.

| Check | Result |
|---|---|
| Concurrent delivery of one request key | 24 HTTP submissions → one receipt, 23 replays |
| Equivalent EDI and JSON with distinct keys | 16 submissions → one interchange, 15 duplicate receipts |
| Concurrent quarantine review | Eight requests with one rowversion → one update, seven conflicts |
| Bounded ingress | Eight SQL lock waiters; ninth request → HTTP 429 |
| SQL process kill | Exit 137; waiting and offline requests → HTTP 503 |
| Persistent-volume restart | Committed totals retained; open transaction rolled back; retry accepted once |
| Public reference comparison | All 86,402 rows × 11 imported fields matched the original CSV |
| Projection comparison | Every recorded canonical payload, airport key, quantity, decimal mass and audit relationship verified |

The measured load uses 512 fictional interchanges / 1,024 shipment rows at four client workers. Machine details, durations and latency percentiles are in the experiment JSON. This is a warm-cache loopback measurement, not a production capacity claim. Container termination does not test host power loss or storage-controller durability.

[Watch the actual operator walkthrough](docs/media/operator-walkthrough.mp4) · [WebM recording](docs/media/operator-walkthrough.webm) · [Screenshot index](docs/SCREENSHOTS.md)

## Run locally

Requires an x64 Docker engine with Linux containers, Python 3.13 and .NET SDK 10.0.404. No cloud account or paid API is used. The SQL Server Developer image is pinned by digest; starting it accepts Microsoft's local development/testing EULA.

~~~text
python scripts/bootstrap_dotnet.py
python scripts/check_source.py
python scripts/lab.py start
python scripts/lab.py init
python scripts/lab.py serve
~~~

Open **http://127.0.0.1:8817**. The bootstrap is optional when the pinned SDK is already installed. It downloads and verifies Microsoft's SDK into ignored .runtime, without modifying global settings.

For tests and genuine browser captures:

~~~text
python -m pip install -r requirements-browser.txt
python -m playwright install chromium
python scripts/validate.py --capture
python scripts/lab.py stop
~~~

Stop the interactive server before running the full validation command. On Windows, an isolated Python environment is recommended; the validation script uses .runtime/browser-env when present. The [runbook](docs/RUNBOOK.md) covers setup, individual checks, API requests, recovery and cleanup.

## Job reference

Built around the C#/.NET, Blazor, API integration and SQL Server responsibilities in Descartes' [official .Net Developer posting](https://jobs.descartes.com/job/Waterloo-_Net-Developer-ON-N2V-1C6/607119817/), verified on 29 November 2026. The posting names Waterloo, Ontario and asks for two or more years of relevant professional experience. Role-specific remote availability and Alberta eligibility were not established.

This is an independent portfolio exercise, not employer work. [Exact role mapping](docs/job-source.json) distinguishes the implemented scope from Azure, production authentication, AI and other unimplemented responsibilities.

## Technical notes

[Architecture and transaction boundary](docs/ARCHITECTURE.md) · [Restricted protocol contract](docs/PROTOCOL.md) · [Threat model and limits](docs/THREAT-MODEL.md) · [Sources and licences](docs/PROVENANCE.md) · [Interview guide](docs/INTERVIEW.md)

Source code is MIT-licensed. OurAirports reference data retains its public-domain licence. Third-party tools retain their own terms.
