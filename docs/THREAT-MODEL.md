# Threat model and limits

The application is a **trusted local demonstration with hostile-input handling**, not a hosted multi-user service. It does not claim authentication, authorization by real identity, tenant isolation, legal compliance or access to carrier systems.

## Boundaries exercised

| Risk | Implemented boundary | Evidence |
|---|---|---|
| Malformed or oversized wire | Incremental parser, strict profile, 128 KiB bound, finite component/segment limits | C# boundary tests, every-byte splits and deterministic fuzz cases |
| JSON ambiguity | Duplicate-property, unknown-member, type, encoding and depth checks | C# and actual HTTP tests |
| Duplicate or ambiguous delivery | Transaction-owned locks, unique keys, exact-wire replay and canonical comparison | Concurrent HTTP/SQL tests |
| Partial acceptance | One transaction across receipt, business rows and audit | Deliberate late constraint failure and held-transaction kill |
| Competing operator updates | SQL rowversion compare-and-set | Eight HTTP and twelve SQL competitors; one winner |
| SQL injection | Bound parameters and fixed stored-procedure entry points | Code boundary; no SQL text is composed from application input |
| Excessive DB privilege | App login has procedure execution only | Actual direct table read/write denial tests |
| Browser content injection | Razor text encoding; no raw HTML rendering of wire; restrictive CSP | Actual hostile-markup browser test |
| Cross-origin browser commands | Loopback binding, exact Host/Origin, explicit API command header | Actual 403 tests |
| Reference drift | Source SHA-256, byte count, row counts, schema and database reference pin | Independent full CSV-to-SQL comparison |
| Forged evidence summaries | Raw-message and relational oracle; deliberate corruptions rejected | Mutation tests |

## Limits that remain

- Local users who can read .runtime can obtain local test credentials. LOCAL_TEST_ actor names label fixtures; they are not verified identities.
- Host/Origin checks and a command header are not a replacement for authentication. Non-browser local clients can set those headers.
- SQL uses TLS with TrustServerCertificate enabled for the self-signed, loopback-only lab. A deployed service would need certificate validation, managed secrets, authorization and network controls.
- The app login cannot write tables directly, but a compromised process with its credentials can call permitted procedures. SQL checks invariants and hashes; it is not a full independent implementation of every EDI syntax rule.
- Source and schema pins detect expected setup mismatch, not hostile administrator tampering. No signed evidence chain or external attestation is claimed.
- Eight permits bound active ingestion work, not total memory, socket count, Blazor circuit count, all API endpoints or database growth. Bodies are read before acquiring that permit. There is no retention policy, full history pagination or Internet-scale abuse control.
- Blazor's file input and editor are demonstration paths. The API supports 128 KiB bodies; large editor changes also depend on Blazor's default SignalR message limits. The UI is intended for the supplied compact fixtures.
- Airport coordinates are reference metadata. The diagram is a labelled schematic marker, not a geographic map, route engine or aviation operational display.
- This is a selected IFTMIN D.01B profile. It does not validate arbitrary EDIFACT messages or establish certification.
- SIGKILL tests a SQL Server process/container crash on the same Docker host and volume. It does not test host power loss, failed disks, filesystem corruption, backups, failover or production disaster recovery.
- Benchmarks share a developer workstation with other activity. SQL cache and process warmup affect results. The checked-in experiment describes only that run.

No real credentials, customer orders, personal contact data or private employer code are included. OurAirports descriptive metadata is public source material; every shipment and operational outcome shown here is generated test traffic.
