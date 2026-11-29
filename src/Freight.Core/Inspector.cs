using System.Text.Json;

namespace Freight.Core;

public sealed class Inspector(IAirportCatalog airports)
{
    public Inspection Inspect(ReadOnlyMemory<byte> raw, string format)
    {
        string wireHash = Contract.Sha(raw.Span);
        var lexer = new EdiLexer();
        byte[]? converted = null;
        try
        {
            if (raw.Length > Contract.MaxBytes) throw Contract.Fail("WIRE_LIMIT", "Interchange exceeds 128 KiB");
            if (format == "json")
            {
                using JsonDocument document = JsonDocument.Parse(raw, new JsonDocumentOptions { MaxDepth = 20 });
                CheckDuplicateProperties(document.RootElement);
                Interchange interchange = document.Deserialize<Interchange>(Contract.Json) ?? throw Contract.Fail("JSON_OBJECT", "Expected an interchange object");
                converted = CanonicalWriter.Write(interchange);
            }
            else if (format != "edifact") throw Contract.Fail("FORMAT", "Supported formats are edifact and json");
            ReadOnlyMemory<byte> edi = converted ?? raw;
            // The same incremental lexer is used by stream clients and normal HTTP bodies.
            for (int offset = 0; offset < edi.Length; offset += 4096)
                lexer.Feed(edi.Span.Slice(offset, Math.Min(4096, edi.Length - offset)));
            lexer.Feed([], final: true);
            Interchange parsed = new ProfileReader(lexer.Segments, lexer.DecimalMark).Read();
            var diagnostics = new List<Diagnostic>();
            EdiSegment[] locations = lexer.Segments.Where(s => s.Tag == "LOC").ToArray();
            int locationIndex = 0;
            foreach (Shipment shipment in parsed.Messages)
            {
                foreach (string code in new[] { shipment.Origin, shipment.Destination })
                {
                    EdiSegment location = locations[locationIndex++];
                    IReadOnlyList<Airport> matches = airports.Find(code);
                    string? issue = matches.Count switch
                    {
                        0 => "AIRPORT_UNKNOWN",
                        > 1 => "AIRPORT_AMBIGUOUS",
                        _ when matches[0].Type is not ("small_airport" or "medium_airport" or "large_airport") => "AIRPORT_TYPE",
                        _ => null
                    };
                    if (issue is null) continue;
                    diagnostics.Add(new Diagnostic(issue, $"{code}: reference contains {matches.Count} match(es)" + (matches.Count == 1 ? $", type {matches[0].Type}" : ""),
                        location.Offset, location.Length, "LOC"));
                }
            }
            // For JSON inputs, diagnostics refer to the normalized EDI preview, explicitly labeled by the UI.
            return new Inspection(Contract.Profile, format, wireHash, Contract.CanonicalHash(parsed), parsed, lexer.Segments, diagnostics, System.Text.Encoding.Latin1.GetString(edi.Span));
        }
        catch (ProfileFailure failure)
        {
            return new Inspection(Contract.Profile, format, wireHash, null, null, lexer.Segments, [failure.Diagnostic],
                converted is null ? null : System.Text.Encoding.Latin1.GetString(converted));
        }
        catch (JsonException)
        {
            return new Inspection(Contract.Profile, format, wireHash, null, null, [], [new Diagnostic("JSON_SHAPE", "Invalid UTF-8 JSON or fields differ from the profile contract", 0, raw.Length)]);
        }
    }

    private static void CheckDuplicateProperties(JsonElement node)
    {
        if (node.ValueKind == JsonValueKind.Object)
        {
            var names = new HashSet<string>(StringComparer.Ordinal);
            foreach (JsonProperty property in node.EnumerateObject())
            {
                if (!names.Add(property.Name)) throw Contract.Fail("JSON_DUPLICATE", $"Repeated property: {property.Name}");
                CheckDuplicateProperties(property.Value);
            }
        }
        else if (node.ValueKind == JsonValueKind.Array)
            foreach (JsonElement child in node.EnumerateArray()) CheckDuplicateProperties(child);
    }
}
