using System.Globalization;
using System.Text;

namespace Freight.Core;

public static class CanonicalWriter
{
    private static readonly Encoding Latin1 = Encoding.GetEncoding(28591, EncoderFallback.ExceptionFallback, DecoderFallback.ExceptionFallback);

    public static byte[] Write(Interchange interchange, bool alternativeSeparators = false)
    {
        if (interchange.Profile != Contract.Profile || interchange.Messages is null || interchange.Messages.Count is < 1 or > Contract.MaxMessages)
            throw Contract.Fail("JSON_PROFILE", "Unsupported profile or message count");
        char component = alternativeSeparators ? '*' : ':', element = alternativeSeparators ? ';' : '+', release = alternativeSeparators ? '!' : '?';
        char end = alternativeSeparators ? '~' : '\'', decimalMark = alternativeSeparators ? ',' : '.';
        string Escape(string? value)
        {
            if (value is null || value.Length > 256) throw Contract.Fail("JSON_VALUE", "A required string is missing or too long");
            var escaped = new StringBuilder();
            foreach (char c in value)
            {
                if (c == component || c == element || c == release || c == end) escaped.Append(release);
                escaped.Append(c);
            }
            return escaped.ToString();
        }
        string Composite(params string[] values) => string.Join(component, values.Select(Escape));
        string Segment(string tag, params string[] encodedElements) => tag + element + string.Join(element, encodedElements) + end;
        string Date(string? value)
        {
            if (!DateTime.TryParseExact(value, "yyyy-MM-dd'T'HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out DateTime date)
                || date.Year is < 2000 or > 2099)
                throw Contract.Fail("JSON_DATE", "This profile uses calendar date/times from 2000 through 2099 without timezone");
            return date.ToString("yyyyMMddHHmm", CultureInfo.InvariantCulture);
        }
        string created = Date(interchange.Created);
        var lines = new List<string> { $"UNA{component}{element}{decimalMark}{release} {end}" };
        lines.Add(Segment("UNB", Composite("UNOC", "3"), Escape(interchange.Sender), Escape(interchange.Recipient),
            Composite(created.Substring(2, 6), created[8..]), Escape(interchange.ControlReference)));
        foreach (Shipment shipment in interchange.Messages)
        {
            if (shipment is null || shipment.Goods is null || shipment.Goods.Count is < 1 or > Contract.MaxGoods)
                throw Contract.Fail("JSON_GOODS", "A shipment requires 1–32 goods items");
            var message = new List<string>
            {
                Segment("UNH", Escape(shipment.Reference), Composite("IFTMIN", "D", "01B", "UN")),
                Segment("BGM", "610", Escape(shipment.Document), "9"),
                Segment("DTM", Composite("137", Date(shipment.Issued), "203")),
                Segment("CNT", Composite("11", shipment.DeclaredPackages.ToString(CultureInfo.InvariantCulture))),
                Segment("LOC", "9", Composite(shipment.Origin, "", "3")),
                Segment("LOC", "11", Composite(shipment.Destination, "", "3")),
                Segment("NAD", "CZ", "", "", Escape(shipment.Consignor)),
                Segment("NAD", "CN", "", "", Escape(shipment.Consignee))
            };
            foreach (GoodsItem goods in shipment.Goods)
            {
                if (goods is null || goods.GrossKg is null) throw Contract.Fail("JSON_GOODS", "A goods item or gross mass is null");
                message.Add(Segment("GID", Escape(goods.Number.ToString(CultureInfo.InvariantCulture)),
                    Composite(goods.Packages.ToString(CultureInfo.InvariantCulture), goods.Packaging)));
                message.Add(Segment("FTX", "AAA", "", "", Escape(goods.Description)));
                message.Add(Segment("MEA", "AAE", "G", Composite("KGM", alternativeSeparators ? goods.GrossKg.Replace('.', ',') : goods.GrossKg)));
            }
            message.Add(Segment("UNT", (message.Count + 1).ToString(CultureInfo.InvariantCulture), Escape(shipment.Reference)));
            lines.AddRange(message);
        }
        lines.Add(Segment("UNZ", interchange.Messages.Count.ToString(CultureInfo.InvariantCulture), Escape(interchange.ControlReference)));
        try { return Latin1.GetBytes(string.Join("\n", lines) + "\n"); }
        catch (EncoderFallbackException) { throw Contract.Fail("JSON_CHARACTER_SET", "UNOC:3 interchange strings must be representable in ISO-8859-1"); }
    }
}
