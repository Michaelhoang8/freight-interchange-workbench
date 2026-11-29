using System.Text;

namespace Freight.Core;

/// <summary>Incremental ISO-8859-1 lexer. Offsets always refer to original bytes, including UNA and line breaks.</summary>
public sealed class EdiLexer
{
    private readonly List<byte> prefix = [];
    private readonly List<EdiSegment> segments = [];
    private readonly List<EdiElement> elements = [];
    private readonly List<EdiComponent> components = [];
    private readonly StringBuilder value = new();
    private int position, segmentStart = -1, componentStart = -1;
    private bool initialized, escaped, complete;
    private byte component = (byte)':', element = (byte)'+', release = (byte)'?', terminator = (byte)'\'';
    public char DecimalMark { get; private set; } = '.';
    public IReadOnlyList<EdiSegment> Segments => segments;

    public void Feed(ReadOnlySpan<byte> bytes, bool final = false)
    {
        if (complete) throw new InvalidOperationException("Lexer is already complete");
        if (position + bytes.Length > Contract.MaxBytes) throw Contract.Fail("WIRE_LIMIT", "Interchange exceeds 128 KiB", position);
        foreach (byte current in bytes)
        {
            int offset = position++;
            if (!initialized)
            {
                prefix.Add(current);
                if (prefix.Count == 3 && !(prefix[0] == 'U' && prefix[1] == 'N' && prefix[2] == 'A'))
                {
                    initialized = true;
                    for (int i = 0; i < prefix.Count; i++) Consume(prefix[i], i);
                    prefix.Clear();
                }
                else if (prefix.Count == 9)
                {
                    byte[] syntax = prefix.Skip(3).ToArray();
                    if (syntax[4] != ' ' || syntax.Where((_, i) => i != 4).Any(b => b < 33 || b > 126 || char.IsLetterOrDigit((char)b))
                        || syntax.Distinct().Count() != 6 || syntax[2] is not ((byte)'.') and not ((byte)','))
                        throw Contract.Fail("UNA_SYNTAX", "UNA requires distinct printable separators, decimal point/comma, and a reserved space", 3, 6, "UNA");
                    component = syntax[0]; element = syntax[1]; DecimalMark = (char)syntax[2]; release = syntax[3]; terminator = syntax[5];
                    initialized = true; prefix.Clear();
                }
                continue;
            }
            Consume(current, offset);
        }
        if (!final) return;
        complete = true;
        if (!initialized) throw Contract.Fail("TRUNCATED_PREFIX", "Incomplete interchange or UNA", 0, position);
        if (escaped) throw Contract.Fail("DANGLING_RELEASE", "Release character is missing its following service character", position - 1);
        if (segmentStart >= 0) throw Contract.Fail("UNTERMINATED_SEGMENT", "Segment has no terminator", segmentStart, position - segmentStart);
        if (segments.Count == 0) throw Contract.Fail("EMPTY_INTERCHANGE", "No segments were supplied");
    }

    private void Consume(byte current, int offset)
    {
        if (segmentStart < 0 && current is 10 or 13) return;
        if (current < 32 || current is >= 127 and <= 159)
            throw Contract.Fail("CONTROL_BYTE", "Control bytes are not allowed inside this UNOC:3 profile", offset);
        if (segmentStart < 0) { segmentStart = offset; componentStart = offset; }
        if (escaped)
        {
            if (current != component && current != element && current != release && current != terminator && current != DecimalMark)
                throw Contract.Fail("INVALID_RELEASE", "This profile permits release only before service characters", offset - 1, 2);
            Append(current, offset); escaped = false; return;
        }
        if (current == release) { escaped = true; return; }
        if (current == component) { FinishComponent(offset); componentStart = offset + 1; return; }
        if (current == element) { FinishElement(offset); componentStart = offset + 1; return; }
        if (current == terminator)
        {
            FinishElement(offset);
            var tag = elements[0].Components;
            if (tag.Count != 1 || tag[0].Value.Length != 3 || tag[0].Value.Any(c => c is < 'A' or > 'Z'))
                throw Contract.Fail("SEGMENT_TAG", "Segment tags must contain three uppercase ASCII letters", segmentStart, Math.Min(3, offset - segmentStart));
            if (segments.Count >= 4096) throw Contract.Fail("SEGMENT_LIMIT", "More than 4096 segments", segmentStart);
            segments.Add(new EdiSegment(tag[0].Value, elements.Skip(1).ToArray(), segmentStart, offset - segmentStart + 1));
            elements.Clear(); segmentStart = -1; componentStart = -1; return;
        }
        Append(current, offset);
    }

    private void Append(byte current, int offset)
    {
        if (value.Length >= 256) throw Contract.Fail("COMPONENT_LIMIT", "A component exceeds 256 characters", componentStart, offset - componentStart + 1);
        value.Append((char)current);
    }
    private void FinishComponent(int offset)
    {
        if (components.Count >= 8) throw Contract.Fail("COMPONENT_COUNT", "A composite has more than eight components", componentStart);
        components.Add(new EdiComponent(value.ToString(), componentStart, offset - componentStart)); value.Clear();
    }
    private void FinishElement(int offset)
    {
        FinishComponent(offset);
        if (elements.Count >= 9) throw Contract.Fail("ELEMENT_LIMIT", "A segment has more than eight data elements", segmentStart);
        elements.Add(new EdiElement(components.ToArray())); components.Clear();
    }
}
