# Interview guide

## A conversational opening

“I built an integration workbench for transport messages because the role combines .NET, Blazor and SQL Server. It takes a small, clearly defined EDIFACT profile or equivalent JSON, shows exactly how the message was decoded, and records either an accepted interchange or an auditable rejection. The part I spent most time on was making retries and failures safe: a duplicate delivery shouldn't create another shipment, and a partially processed message shouldn't leave half an order in the database.”

## Where did the data come from?

“The real data is OurAirports' airport reference CSV. I downloaded a specific commit from the publisher's repository, kept its licence and checksum, and imported all 86,402 records into SQL Server. The shipment traffic is fictional. I use real Canadian airport codes to exercise reference resolution, but the project doesn't claim those airports carried these shipments.”

## What is the difficult technical part?

“There are two kinds of duplicate. If a sender retries the exact same HTTP request key and bytes, it should receive the same receipt. If it sends the same business message in a different wire format, I still want a separate delivery record, but only one set of shipment rows. I use request-key and sender/control-reference locks inside SQL transactions, and compare canonical content for the second case.”

Show the mixed EDI/JSON experiment and then its receipt IDs in the database snapshot. Avoid saying “exactly-once delivery”; the network can always repeat or lose responses.

## How does a failure become visible?

“I deliberately held an outer transaction after inserts, confirmed other readers couldn't see those rows, and sent eight requests waiting on its key. SQL's lock view showed the real wait queue. A ninth request got a 429 instead of waiting indefinitely. Then I killed the SQL container. Waiting requests returned 503, and after restart the old committed totals were still there while the uncommitted receipt was gone. Retrying the interrupted key created one accepted result, and repeating it returned that same receipt.”

That is process-crash recovery on a local volume, not proof against power loss or a production disaster-recovery design.

## How did you check your own implementation?

“I didn't only test the parser against its own writer. There's a hand-written golden wire, every possible byte-split test, malformed cases and deterministic fuzz input. A separate Python parser uses a different multipass approach to reconstruct meaning from the saved raw bytes. It compares the full SQL projection, exact decimal values, source airport IDs and audit relationships. I also corrupt copies of the evidence to make sure the checker fails.”

## Why a restricted profile?

“EDIFACT is a family of directories and partner agreements, not one loose text format. I chose a narrow contract that I could explain and test: two endpoint locations, shipper and consignee, carton counts and gross mass. Unsupported fields are rejected rather than quietly ignored. One useful detail from checking the actual D.01B directory was that a party-name component is limited to 35 characters; newer directories differ.”

## What does the UI demonstrate?

“It is a Blazor application, not a static mockup. Clicking a segment updates its decoded components. A validation error jumps to the original byte range. I can record a rejected wire, replay the request, inspect its audit and acknowledge the exact observed rowversion. Two reviewers can't both approve the same stale version. Acknowledging only records the review—it doesn't manufacture an accepted shipment.”

## What did testing uncover?

- The original local server configuration rendered HTML without serving the Blazor runtime in its non-development environment. An actual interactive browser check exposed that; LocalLab static assets and an interactive-ready assertion fixed it.
- A string component parameter initially rendered its literal identifier on rejected wires. A screenshot review and a diagnostic-wire assertion caught it.
- SqlClient could report cancellation as SqlException rather than only OperationCanceledException. The store now preserves the cancellation contract when the token is cancelled.
- Docker's unspecified published port changed after restart. The lab now selects an available loopback port and explicitly publishes it so the application endpoint survives the failure drill.

## What would be next in a production version?

“I would start with the actual partner implementation guide and interoperability fixtures, then authentication, transport security with certificate validation, tenant boundaries, retention and audit policy, migrations, deployment monitoring and capacity tests. I'd also add real pagination and a proper review workflow. I wouldn't claim this local demo replaces those steps.”

## Resume wording

“Built a .NET/Blazor integration workbench with a restricted EDIFACT parser, canonical JSON interoperability and SQL Server transactional acceptance; validated concurrent replay, quarantine review and process-crash recovery against real SQL Server.”

“Imported and independently reconciled a checksum-pinned 86,402-row public airport reference, and verified stored shipment projections using a separate Python oracle.”

Use only statements you can explain and reproduce. Present it as an independent portfolio project, not paid experience, employer work or real shipment processing.
