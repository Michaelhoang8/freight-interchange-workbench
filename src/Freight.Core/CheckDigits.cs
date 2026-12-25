namespace Freight.Core;

/// <summary>
/// The extra digit at the end of a number, worked out from the others so that a slip of the finger shows.
/// Each kind is tried against every wrong digit and every swapped pair there could be.
/// </summary>
public static class CheckDigits
{
    public delegate char Digit(ReadOnlySpan<char> body);
    public sealed record Kind(string Id, string Sample, Digit Digit);
    public sealed record Missed(long Tried, long Caught, IReadOnlyList<string> Slips);
    public sealed record Score(string Id, string Sample, Missed Typed, Missed Swapped);

    /// <summary>ISO 6346, painted on every shipping container: letters and digits, doubled each step, mod 11.</summary>
    public static char Container(ReadOnlySpan<char> body)
    {
        int sum = 0;
        for (int i = 0; i < 10; i++)
        {
            // Letters count up from 10 and skip 11, 22 and 33, which mod 11 can't see.
            int value = body[i] <= '9' ? body[i] - '0' : body[i] - 'A' + 10;
            if (body[i] > '9') value += value >= 31 ? 3 : value >= 21 ? 2 : value >= 11 ? 1 : 0;
            sum += value << i;
        }
        return (char)('0' + sum % 11 % 10); // 10 becomes 0, which costs it a little
    }

    /// <summary>An air waybill's last digit is its seven-digit serial number, mod 7.</summary>
    public static char AirWaybill(ReadOnlySpan<char> body) => (char)('0' + int.Parse(body[^7..], System.Globalization.CultureInfo.InvariantCulture) % 7);

    /// <summary>EAN-13, under the barcode on nearly everything in a shop: times 1, times 3, mod 10.</summary>
    public static char Barcode(ReadOnlySpan<char> body)
    {
        int sum = 0;
        for (int i = 0; i < body.Length; i++) sum += (body[i] - '0') * (i % 2 == 0 ? 1 : 3);
        return (char)('0' + (10 - sum % 10) % 10);
    }

    /// <summary>Luhn, on bank cards: double every other digit and add the digits of the answer.</summary>
    public static char Card(ReadOnlySpan<char> body)
    {
        int sum = 0;
        for (int i = 0; i < body.Length; i++)
        {
            int digit = body[^(i + 1)] - '0';
            if (i % 2 == 0) digit = digit > 4 ? digit * 2 - 9 : digit * 2;
            sum += digit;
        }
        return (char)('0' + (10 - sum % 10) % 10);
    }

    /// <summary>ISBN-10, on books before 2007: mod 11, with an X standing in for 10.</summary>
    public static char Book(ReadOnlySpan<char> body)
    {
        int sum = 0;
        for (int i = 0; i < body.Length; i++) sum += (body[i] - '0') * (10 - i);
        int rest = (11 - sum % 11) % 11;
        return rest == 10 ? 'X' : (char)('0' + rest);
    }

    private static readonly string[] Damm = ["0317598642", "7092154863", "4206871359", "1750983426", "6123045978", "3674209581", "5869720134", "8945362017", "9438617205", "2581436790"];

    /// <summary>Michael Damm's table, from 2004. One ordinary digit, and it misses nothing here.</summary>
    public static char Table(ReadOnlySpan<char> body)
    {
        int row = 0;
        foreach (char c in body) row = Damm[row][c - '0'] - '0';
        return (char)('0' + row);
    }

    // Sample is a number without its last digit.
    public static readonly IReadOnlyList<Kind> Kinds =
    [
        new("container", "CSQU305438", Container),
        new("waybill", "0001812345", AirWaybill),
        new("barcode", "501234567890", Barcode),
        new("card", "123456789012345", Card),
        new("book", "123456789", Book),
        new("table", "123456789", Table),
    ];

    /// <summary>
    /// Takes a million numbers, keeps the front of the sample and runs the last six digits through everything
    /// from 000000 to 999999, then makes every slip there is in those six and the check digit.
    /// </summary>
    public static Score Try(Kind kind)
    {
        long typed = 0, typedCaught = 0, swapped = 0, swappedCaught = 0;
        var typedMissed = new SortedSet<string>(StringComparer.Ordinal);
        var swapMissed = new SortedSet<string>(StringComparer.Ordinal);
        char[] whole = (kind.Sample + "0").ToCharArray();
        int last = whole.Length - 1;
        for (int n = 0; n < 1_000_000; n++)
        {
            for (int i = 0, rest = n; i < 6; i++, rest /= 10) whole[last - 1 - i] = (char)('0' + rest % 10);
            whole[last] = kind.Digit(whole.AsSpan(0, last));
            for (int at = last - 6; at <= last; at++)
            {
                char was = whole[at];
                for (char now = '0'; now <= '9'; now++)
                {
                    if (now == was) continue;
                    typed++;
                    whole[at] = now;
                    if (Shows(kind, whole)) typedCaught++;
                    else typedMissed.Add($"{was}{now}");
                }
                whole[at] = was;
                if (at == last || whole[at + 1] == was) continue;
                swapped++;
                (whole[at], whole[at + 1]) = (whole[at + 1], was);
                if (Shows(kind, whole)) swappedCaught++;
                else swapMissed.Add($"{was}{whole[at]}");
                (whole[at], whole[at + 1]) = (was, whole[at]);
            }
        }
        return new(kind.Id, kind.Sample + kind.Digit(kind.Sample), new(typed, typedCaught, [.. typedMissed]), new(swapped, swappedCaught, [.. swapMissed]));
    }

    /// <summary>True when the number no longer adds up, so somebody would notice.</summary>
    public static bool Shows(Kind kind, ReadOnlySpan<char> whole) => whole[..^1].Contains('X') || kind.Digit(whole[..^1]) != whole[^1];
}
