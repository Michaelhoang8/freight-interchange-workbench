using System.Text.Json;
using Freight.Core;
using Xunit;

namespace Freight.Tests;

public class CheckDigitTests
{
    private static CheckDigits.Kind Kind(string id) => CheckDigits.Kinds.Single(k => k.Id == id);

    [Theory]
    [InlineData("container", "CSQU305438", '3')] // the example in ISO 6346
    [InlineData("barcode", "400638133393", '1')]
    [InlineData("card", "7992739871", '3')]
    [InlineData("book", "030640615", '2')]
    [InlineData("book", "123456789", 'X')]
    [InlineData("table", "572", '4')] // the example in Damm's thesis
    [InlineData("waybill", "0001234567", '5')]
    public void PublishedExamplesEndInTheRightDigit(string id, string body, char digit)
        => Assert.Equal(digit, Kind(id).Digit(body));

    [Fact]
    public void ASlipShowsOrDoesNot()
    {
        Assert.False(CheckDigits.Shows(Kind("card"), "1234567890123452"));
        Assert.True(CheckDigits.Shows(Kind("card"), "1234567890123542"));
        Assert.False(CheckDigits.Shows(Kind("card"), "1234567809123452")); // 90 and 09 look the same to it
        Assert.True(CheckDigits.Shows(Kind("book"), "12345678X9"));
    }

    [Theory]
    [InlineData("waybill")]
    [InlineData("table")]
    public void TheCommittedCountIsCurrent(string id)
    {
        string folder = AppContext.BaseDirectory;
        while (!File.Exists(Path.Combine(folder, "wrong/results.json"))) folder = Path.GetDirectoryName(folder)!;
        using JsonDocument saved = JsonDocument.Parse(File.ReadAllText(Path.Combine(folder, "wrong/results.json")));
        JsonElement expected = saved.RootElement.EnumerateArray().Single(e => e.GetProperty("id").GetString() == id);
        string actual = JsonSerializer.Serialize(CheckDigits.Try(Kind(id)), new JsonSerializerOptions(JsonSerializerDefaults.Web));
        Assert.Equal(expected.GetRawText(), actual);
    }
}
