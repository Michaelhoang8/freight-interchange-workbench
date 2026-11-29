# Restricted partner profile

Profile identifier: **air-freight-iftmin-01b-v1**.

This is an original implementation guide for a small fictional partner exchange. It selects part of the UNECE IFTMIN D.01B message structure and imposes narrower business rules. Passing it does not establish full EDIFACT conformance, carrier acceptance, customs compliance or compatibility with an arbitrary trading partner.

## Wire and envelope

The wire uses ISO-8859-1 with UNOC:3. UTF-8 EDIFACT and other syntax versions are not accepted. The optional nine-byte UNA declares distinct component, element, decimal, release, reserved-space and segment-terminator positions. Without UNA, the defaults are colon, plus, decimal point, question mark and apostrophe. Decimal comma is supported with an explicit UNA.

The release character escapes service characters. Escaped delimiters remain part of their component value. CR/LF is permitted between segments, included in original offsets, and rejected inside a segment. Other control bytes are rejected. Offsets are zero-based original byte indices; the wire list displays hexadecimal while diagnostic labels display decimal. JSON diagnostics explicitly refer to the generated EDI preview.

~~~text
UNA (optional)
UNB+UNOC:3+sender+recipient+YYMMDD:HHMM+control'
  UNH+messageReference+IFTMIN:D:01B:UN'
  BGM+610+documentReference+9'
  DTM+137:CCYYMMDDHHMM:203'
  CNT+11:totalPackages'
  LOC+9+originIata::3'
  LOC+11+destinationIata::3'
  NAD+CZ+++consignor'
  NAD+CN+++consignee'
    GID+itemNumber+packages:CT'
    FTX+AAA+++description'
    MEA+AAE+G+KGM:grossMass'
  UNT+segmentCount+messageReference'
UNZ+messageCount+control'
~~~

One interchange has 1–64 messages. Each message has 1–32 consecutive GID/FTX/MEA groups. UNT counts every segment from UNH through UNT, including both; UNZ counts messages because functional groups are unsupported. Header/trailer references must match, and message references must be unique within an interchange.

## Profile rules

| Field | Rule |
|---|---|
| Sender and recipient | 1–35 uppercase ASCII letters, digits, underscores or hyphens |
| Control / message reference | Same alphabet, 1–14 characters |
| Document reference | Same alphabet, 1–35 characters |
| UNB date | Two-digit year interpreted only as 2000–2099 |
| DTM date | Valid calendar date/time, 2000–2099, minute precision |
| Timezone | None asserted; these are local calendar fields |
| Airports | Three uppercase IATA letters; exactly one supported row in the pinned source; different endpoints |
| Airport types | small_airport, medium_airport, large_airport |
| Party names | One C080 component, 1–35 characters, not whitespace-only |
| Goods description | One text component, 1–70 characters, not whitespace-only |
| Goods item number | Unique within a message; integer 1–9,999 |
| Packages per goods item | Integer 1–100,000; CT cartons only |
| Declared packages | Sum of goods packages, 1–3,200,000 |
| Gross mass | Positive decimal ≤999,999,999 kg, at most three fractional digits |

The 35-character party-name limit is taken from the **D.01B** C080/3036 definition; newer directories can use different widths. The database has capacity beyond that width, but the partner-profile validator rejects a longer party component before acceptance.

The lexer limits input to 128 KiB, 4,096 segments, eight data elements per segment, eight components per element, and 256 decoded characters per component. Unknown segments, extra fields and unsupported alternatives fail closed. This does not implement functional groups, repetitions, attachments, EDI signatures, CONTRL acknowledgements, transport encryption, dangerous-goods instructions or cancellations.

## JSON interoperability

The exact [canonical fixture](../data/fixtures/canonical.json) is the JSON input contract. Field names are case-sensitive, unknown fields and duplicate object properties are rejected, and maximum JSON depth is 20. UTF-8 JSON text is allowed only when string values can be represented in this UNOC wire profile.

JSON is converted into EDI and passed through the same parser and validation rules. Its wire hash still covers the **original JSON bytes**. Its canonical hash can match an equivalent EDI document. Gross mass is a decimal string so binary floating-point conversion does not silently alter the value. Null required strings, missing numeric values, unsupported characters and invalid ranges become explicit diagnostics.

## Directory references

These are primary UNECE references, not redistributed copies of the complete standard:

- [IFTMIN D.01B message directory](https://service.unece.org/trade/untdid/d01b/trmd/iftmin_c.htm): selected message structure.
- [UN/EDIFACT syntax overview](https://unece.org/fileadmin/DAM/trade/edifact/untdid/d422_s.htm) and [service-segment annex](https://unece.org/trade/uncefact/unedifact/part-4-Annex-B): separators and envelope structure.
- [D.01B C080](https://unece.org/fileadmin/DAM/trade/untdid/d01b/trcd/trcdc080.htm) and [3036](https://unece.org/fileadmin/DAM/trade/untdid/d01b/tred/tred3036.htm): party-name component limit.
- [D.01B LOC](https://service.unece.org/trade/untdid/d01b/trsd/trsdloc.htm), [D.00B agency codes](https://service.unece.org/trade/untdid/d00b/tred/tred3055.htm): location composite and IATA agency code 3.
- [D.01B document codes](https://service.unece.org/trade/untdid/d01b/tred/tred1001.htm): forwarding-instructions code 610.
- [D.01B party codes](https://service.unece.org/trade/untdid/d01b/tred/tred3035.htm): CZ and CN.
- [D.19A text subject codes](https://service.unece.org/trade/untdid/d19a/tred/tred4451.htm): AAA goods description, used only as a supporting code explanation, not a newer message grammar.
- [D.96B control-count codes](https://service.unece.org/trade/untdid/d96b/uncl/uncl6069.htm): package count qualifier 11.
- [D.99B measurement-purpose codes](https://service.unece.org/trade/untdid/d99b/tred/tred6311.htm) and [D.01A measured attributes](https://service.unece.org/trade/untdid/d01a/tred/tred6313.htm): AAE measurement and G gross mass.
- [UNECE Recommendation 21, revision 2](https://unece.org/sites/default/files/2023-10/rec21rev2_ecetrd211E.pdf): CT carton.

Some service.unece.org direct requests return 403 from this environment; official indexed content and the UNECE-hosted directory mirror were used for verification. Nearby-release code references above are identified explicitly and do not imply that the implementation supports those directory versions.
