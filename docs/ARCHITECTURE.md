# Architecture

The unit of acceptance is an interchange. All messages in it pass the restricted partner profile and reference checks before any shipment effect is committed.

~~~mermaid
flowchart LR
  A[Original EDI or JSON bytes] --> B[128 KiB envelope]
  B --> C[8 active ingestion permits]
  C --> D[Incremental lexer and profile validator]
  D --> E[Canonical record and diagnostics]
  E --> F[SQL transaction]
  F --> G[Receipt and audit]
  F --> H[Interchange / shipments / goods]
  G --> I[Blazor inspector and review]
  H --> I
  J[Pinned OurAirports CSV] --> K[Hash-checked catalog and SQL reference]
  K --> D
  K --> F
~~~

## Components

| Component | Responsibility |
|---|---|
| Freight.Core | Byte lexer, restricted grammar, canonical record, JSON conversion, source validation |
| Freight.Storage | SQL setup, explicit app identity, parameterized procedure access |
| Freight.Web | Loopback Kestrel API and actual server-interactive Blazor UI |
| Freight.Tool | Initialization, fixture seed, inspection, explicit transaction-hold drill |
| scripts/experiment.py | Real HTTP contention, SQL lock observation, container kill/restart and measurement |
| scripts/verify_evidence.py | Independent multipass Python wire parser and relational/source oracle |

## Wire identity and semantic identity

Wire SHA-256 covers exactly the received bytes, including whitespace and encoding. Canonical SHA-256 covers the UTF-8 JSON emitted from typed records in a stable property order. Decimal mass strings normalize their numeric meaning; names, descriptions and case are preserved.

The request key identifies **one format and one exact wire hash**. Repeating it returns the existing receipt. Changing its wire or format returns 409. This decision is protected by a transaction-owned SQL application lock, not an in-process dictionary.

The business identity is **sender + control reference**, deliberately scoped by this partner contract. Distinct request keys with identical canonical content create separate Duplicate receipts pointing to the same interchange. Reusing that identity for different content creates a Quarantined receipt with CONTROL_REFERENCE_REUSE and no additional shipment rows. The sender's recipient field is part of the canonical payload; changing it is a conflicting reuse.

This is idempotent business effect handling. It does not claim exactly-once network delivery.

## Commit boundary

RecordReceipt begins a SQL transaction, takes the request lock, checks replay, then takes the sender/control lock when appropriate. It resolves airport keys, inserts interchange, shipments, goods, receipt and audit, and commits. SQL constraints provide a second line of checks for quantities, relationships and package totals.

An HTTP success is emitted after the procedure commits and the receipt detail can be read. A network failure after commit can leave the caller uncertain. The caller retries **the same key with the same bytes**; it must not invent a new key to hide the ambiguity. A failed detail read after a successful commit can also return 503; the retry returns the durable receipt.

Quarantine records original bytes and diagnostics in the same receipt/audit transaction, but produces no interchange, shipment or goods rows. Acknowledgement records who reviewed the rejection and a note. Correcting the data is a new submission with a new request key; a business-content change also needs a new control reference.

## Concurrency and bounded work

Ingestion has eight active permits and no application waiting queue. Busy callers receive 429 with Retry-After: 1. SQL lock/deadlock retries are bounded to three attempts; ambiguous connection failures are returned as 503 for explicit same-key retry. SQL application locks have a ten-second wait and receipt commands have a twenty-second command timeout.

The bound covers active inspection/record operations, not total process memory or every HTTP connection. Request bodies are limited to 128 KiB but read before permit acquisition. GET endpoints and review commands are not under the ingestion semaphore. The app is a loopback test tool, not an Internet-facing admission-control design.

The source lookup dictionary is immutable after load. SQL keeps a full reference table indexed by IATA, retaining ambiguous entries rather than choosing the first one. Both sides reject missing, ambiguous or unsupported airport types.

## Read and review consistency

Read-committed snapshot isolation keeps readers from observing uncommitted business rows. GetReceipt uses one explicit SNAPSHOT transaction across the receipt and audit result sets. A review update compares the observed eight-byte rowversion, requires Unreviewed quarantine state, then appends its audit entry in the same transaction. A competing review returns 409.

The ledger intentionally exposes the latest 100 receipts; its state tabs filter that bounded window. This is not full-text search or a paginated historical archive.

## SQL permissions and initialization

The web app uses FreightApp, which can execute only the six application procedures. Integration tests prove it cannot directly SELECT, UPDATE or DELETE the tables. Setup uses a separate generated local admin credential. Credentials remain in ignored .runtime.

Initialization creates only the dedicated FreightLab database. Reference import is bulk-copied transactionally and pinned by SHA-256 and row count. The embedded schema script hash is recorded at initialization; a different script or an unversioned nonempty database fails closed. There is no automatic destructive migration. An administrator who can change the schema or reference table is outside this trust boundary.

## Alternatives considered

A generic EDI library would widen syntax support but obscure the parsing/offset exercise. This implementation therefore declares a small explicit contract and tests every byte split. It does not claim broad interoperability.

SQLite would simplify setup but would not exercise the job's SQL Server procedures, rowversion, application locks and SQL permissions. A real Developer container supplies those semantics.

Automatically releasing quarantine on acknowledgement would mix review with transport acceptance. Keeping them separate makes the original rejection and corrected submission auditable.
