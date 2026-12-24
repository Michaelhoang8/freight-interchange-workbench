using System.Globalization;
using System.Text.RegularExpressions;

namespace Freight.Core;

/// <summary>One deliberately restricted IFTMIN D.01B implementation guide, not the complete directory.</summary>
public sealed partial class ProfileReader(IReadOnlyList<EdiSegment> segments, char decimalMark)
{
    private int cursor;
    private EdiSegment current = new("", [], 0, 0);

    public Interchange Read()
    {
        Take("UNB", 5); Composite(0, 2); Is(0, "UNOC", 0); Is(0, "3", 1);
        string sender = Identifier(Simple(1), 35), recipient = Identifier(Simple(2), 35);
        Composite(3, 2);
        string created = Date(Component(3, 0) + Component(3, 1), true);
        string reference = Identifier(Simple(4), 14);
        var messages = new List<Shipment>();
        var references = new HashSet<string>(StringComparer.Ordinal);
        while (Peek() == "UNH")
        {
            if (messages.Count >= Contract.MaxMessages) Error("MESSAGE_LIMIT", "More than 64 messages in one interchange");
            int first = cursor;
            Take("UNH", 2); string messageReference = Identifier(Simple(0), 14);
            if (!references.Add(messageReference)) Error("MESSAGE_REFERENCE_DUPLICATE", "Message references must be unique within an interchange");
            Composite(1, 4); Is(1, "IFTMIN", 0); Is(1, "D", 1); Is(1, "01B", 2); Is(1, "UN", 3);
            Take("BGM", 3); Is(0, "610"); string document = Identifier(Simple(1), 35); Is(2, "9");
            Take("DTM", 1); Composite(0, 3); Is(0, "137", 0); string issued = Date(Component(0, 1), false); Is(0, "203", 2);
            Take("CNT", 1); Composite(0, 2); Is(0, "11", 0); int total = Integer(Component(0, 1), 3_200_000);
            Take("LOC", 2); Is(0, "9"); Composite(1, 3); string origin = Airport(Component(1, 0)); Is(1, "", 1); Is(1, "3", 2);
            Take("LOC", 2); Is(0, "11"); Composite(1, 3); string destination = Airport(Component(1, 0)); Is(1, "", 1); Is(1, "3", 2);
            if (origin == destination) Error("SAME_ENDPOINT", "Origin and destination must differ in this profile");
            Take("NAD", 4); Is(0, "CZ"); Is(1, ""); Is(2, ""); string consignor = Text(Simple(3), 35);
            Take("NAD", 4); Is(0, "CN"); Is(1, ""); Is(2, ""); string consignee = Text(Simple(3), 35);
            var goods = new List<GoodsItem>();
            var itemNumbers = new HashSet<int>();
            while (Peek() == "GID")
            {
                if (goods.Count >= Contract.MaxGoods) Error("GOODS_LIMIT", "More than 32 goods items in one message");
                Take("GID", 2); int number = Integer(Simple(0), 9999); Composite(1, 2);
                if (!itemNumbers.Add(number)) Error("GOODS_NUMBER_DUPLICATE", "Goods item numbers must be unique within a message");
                int packages = Integer(Component(1, 0), 100_000); Is(1, "CT", 1);
                Take("FTX", 4); Is(0, "AAA"); Is(1, ""); Is(2, ""); string description = Text(Simple(3));
                Take("MEA", 3); Is(0, "AAE"); Is(1, "G"); Composite(2, 2); Is(2, "KGM", 0);
                string mass = Mass(Component(2, 1));
                goods.Add(new GoodsItem(number, packages, "CT", description, mass));
            }
            if (goods.Count == 0) Error("GOODS_REQUIRED", "At least one goods item is required by this profile");
            if (goods.Sum(g => g.Packages) != total) Error("PACKAGE_TOTAL", "CNT package count differs from the sum of GID package counts");
            Take("UNT", 2);
            if (Integer(Simple(0), 4096) != cursor - first) Error("UNT_COUNT", "UNT count must include UNH through UNT");
            if (Simple(1) != messageReference) Error("UNT_REFERENCE", "UNT reference differs from UNH");
            messages.Add(new Shipment(messageReference, document, issued, origin, destination, consignor, consignee, total, goods));
        }
        if (messages.Count == 0) Error("MESSAGE_REQUIRED", "At least one message is required");
        Take("UNZ", 2);
        if (Integer(Simple(0), Contract.MaxMessages) != messages.Count) Error("UNZ_COUNT", "UNZ count differs from the number of messages");
        if (Simple(1) != reference) Error("UNZ_REFERENCE", "UNZ control reference differs from UNB");
        if (cursor != segments.Count) Error("TRAILING_SEGMENT", "No segments may follow UNZ");
        return new Interchange(Contract.Profile, sender, recipient, reference, created, messages);
    }

    private string? Peek() => cursor < segments.Count ? segments[cursor].Tag : null;
    private void Take(string tag, int fields)
    {
        if (cursor >= segments.Count) Error("MISSING_SEGMENT", $"Expected {tag} before end of interchange");
        current = segments[cursor++];
        if (current.Tag != tag) Error("SEGMENT_ORDER", $"Expected {tag}; found {current.Tag}");
        if (current.Elements.Count != fields) Error("FIELD_COUNT", $"{tag} requires exactly {fields} data elements in this profile");
    }
    private string Component(int element, int component) => current.Elements[element].Components[component].Value;
    private void Composite(int element, int count)
    {
        if (current.Elements[element].Components.Count != count) Error("COMPOSITE_COUNT", $"{current.Tag} element {element + 1} requires {count} components");
    }
    private string Simple(int element) { Composite(element, 1); return Component(element, 0); }
    private void Is(int element, string expected, int? component = null)
    {
        string value = component is null ? Simple(element) : Component(element, component.Value);
        if (value != expected) Error("PROFILE_CODE", $"{current.Tag} element {element + 1} requires '{expected}'");
    }
    private string Identifier(string value, int max)
    {
        if (value.Length == 0 || value.Length > max || !IdentifierPattern().IsMatch(value)) Error("IDENTIFIER", $"Identifier must contain 1–{max} uppercase letters, digits, hyphens or underscores");
        return value;
    }
    private string Airport(string value)
    {
        if (!AirportPattern().IsMatch(value)) Error("AIRPORT_CODE", "An endpoint must be a three-letter uppercase IATA code");
        return value;
    }
    private string Text(string value, int maximum = 70)
    {
        if (string.IsNullOrWhiteSpace(value) || value.Length > maximum) Error("TEXT_LENGTH", $"Text must contain 1–{maximum} characters");
        return value;
    }
    private int Integer(string value, int maximum)
    {
        if (!DigitsPattern().IsMatch(value) || !int.TryParse(value, NumberStyles.None, CultureInfo.InvariantCulture, out int number) || number < 1 || number > maximum)
            throw Contract.Fail("INTEGER_RANGE", $"Expected a whole number from 1 through {maximum}", current.Offset, current.Length, current.Tag);
        return number;
    }
    private string Mass(string value)
    {
        string normalized = decimalMark == ',' ? value.Replace(',', '.') : value;
        if (decimalMark == ',' && value.Contains('.')) Error("DECIMAL_MARK", "Mass uses a decimal point although UNA declares comma");
        if (!MassPattern().IsMatch(normalized) || !decimal.TryParse(normalized, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal mass) || mass <= 0 || mass > 999_999_999m)
            throw Contract.Fail("MASS_RANGE", "Gross mass must be positive, at most 999999999 kg, with at most three fractional digits", current.Offset, current.Length, current.Tag);
        return mass.ToString("0.###", CultureInfo.InvariantCulture);
    }
    private string Date(string value, bool envelope)
    {
        // The partner profile fixes UNB two-digit years to 2000–2099; no timezone is asserted.
        string expanded = envelope ? "20" + value : value;
        if (!DateTime.TryParseExact(expanded, "yyyyMMddHHmm", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date) || date.Year is < 2000 or > 2099)
            throw Contract.Fail("DATE_FORMAT", "Expected a valid calendar date/time in the documented profile format", current.Offset, current.Length, current.Tag);
        return date.ToString("yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture);
    }
    private void Error(string code, string message) => throw Contract.Fail(code, message, current.Offset, current.Length, current.Tag);
    [GeneratedRegex("^[A-Z0-9_-]+$")] private static partial Regex IdentifierPattern();
    [GeneratedRegex("^[A-Z]{3}$")] private static partial Regex AirportPattern();
    [GeneratedRegex("^[0-9]+$")] private static partial Regex DigitsPattern();
    [GeneratedRegex("^[0-9]{1,9}(\\.[0-9]{1,3})?$")] private static partial Regex MassPattern();
}
