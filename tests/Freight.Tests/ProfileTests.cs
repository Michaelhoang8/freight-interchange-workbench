using System.Text;
using Freight.Core;
using Xunit;

namespace Freight.Tests;

public class ProfileTests
{
    [Theory]
    [InlineData(35, true)]
    [InlineData(36, false)]
    public void D01BPartyNameHonorsThe35CharacterComponentLimit(int length, bool valid)
    {
        string changed = Wire.Replace("LOCAL TEST SHIPPER", new string('A', length), StringComparison.Ordinal);
        Assert.Equal(valid, Inspect(changed).Valid);
        Interchange original = Inspect(Wire).Interchange!;
        Interchange modified = original with { Messages = [original.Messages[0] with { Consignor = new string('A', length) }] };
        Assert.Equal(valid, new Inspector(Catalog).Inspect(Encoding.UTF8.GetBytes(Contract.Encode(modified)), "json").Valid);
    }

    [Fact]
    public void RejectedJsonRetainsTheExactConvertedWireForDiagnosticOffsets()
    {
        Interchange original = Inspect(Wire).Interchange!;
        Interchange invalid = original with { Messages = [original.Messages[0] with { DeclaredPackages = 13 }] };
        Inspection result = new Inspector(Catalog).Inspect(Encoding.UTF8.GetBytes(Contract.Encode(invalid)), "json");
        Assert.False(result.Valid);
        Assert.NotNull(result.EdiPreview);
        Assert.Contains("CNT+11:13'", result.EdiPreview);
        Assert.All(result.Segments, segment =>
            Assert.Equal(segment.Tag, result.EdiPreview.Substring(segment.Offset, 3)));
    }

    [Fact]
    public void RepeatedUnknownAirportDiagnosticsPointToTheirOwnMessageLocations()
    {
        Interchange original = Inspect(Wire).Interchange!;
        Shipment first = original.Messages[0] with { Origin = "QQQ" };
        Interchange invalid = original with { Messages = [first, first with { Reference = "M2" }] };
        Inspection result = new Inspector(Catalog).Inspect(CanonicalWriter.Write(invalid), "edifact");
        Assert.Equal(2, result.Diagnostics.Count);
        Assert.Equal(2, result.Diagnostics.Select(d => d.Offset).Distinct().Count());
        Assert.All(result.Diagnostics, diagnostic => Assert.Equal("AIRPORT_UNKNOWN", diagnostic.Code));
    }

    private const string Wire = """
        UNA:+.? '
        UNB+UNOC:3+LOCAL_TEST_A+LOCAL_TEST_B+261129:0500+LAB0001'
        UNH+M1+IFTMIN:D:01B:UN'
        BGM+610+FIXTURE-001+9'
        DTM+137:202611290500:203'
        CNT+11:12'
        LOC+9+YYC::3'
        LOC+11+YVR::3'
        NAD+CZ+++LOCAL TEST SHIPPER'
        NAD+CN+++LOCAL TEST RECIPIENT'
        GID+1+12:CT'
        FTX+AAA+++TEST?'S PARTS ?+ SAMPLE??'
        MEA+AAE+G+KGM:125.500'
        UNT+12+M1'
        UNZ+1+LAB0001'
        """;
    private static readonly AirportCatalog Catalog = new([
        new Airport(1973,"CYYC","large_airport","Calgary International Airport","CA","CA-AB","Calgary","YYC","CYYC",51.1139m,-114.019997m),
        new Airport(1941,"CYVR","large_airport","Vancouver International Airport","CA","CA-BC","Vancouver","YVR","CYVR",49.1939m,-123.184m)
    ],"unit-fixture");
    private static byte[] Bytes(string text) => Encoding.Latin1.GetBytes(text);
    private static Inspection Inspect(string text) => new Inspector(Catalog).Inspect(Bytes(text),"edifact");

    [Fact] public void ManualWirePreservesReleasedCharactersAndNormalizesOnlyNumericMeaning()
    {
        Inspection result=Inspect(Wire);
        Assert.True(result.Valid,Contract.Encode(result.Diagnostics));
        Shipment shipment=Assert.Single(result.Interchange!.Messages);
        Assert.Equal("2026-11-29T05:00",result.Interchange.Created);
        Assert.Equal("YYC",shipment.Origin);Assert.Equal("YVR",shipment.Destination);
        GoodsItem goods=Assert.Single(shipment.Goods);
        Assert.Equal("TEST'S PARTS + SAMPLE?",goods.Description);
        Assert.Equal("125.5",goods.GrossKg);Assert.Equal(12,goods.Packages);
    }

    [Fact] public void EveryByteSplitProducesIdenticalTokensAndOffsets()
    {
        byte[] bytes=Bytes(Wire);var expected=new EdiLexer();expected.Feed(bytes,true);
        string baseline=Contract.Encode(expected.Segments);
        for(int split=0;split<=bytes.Length;split++)
        {
            var lexer=new EdiLexer();lexer.Feed(bytes.AsSpan(0,split));lexer.Feed(bytes.AsSpan(split),true);
            Assert.Equal(baseline,Contract.Encode(lexer.Segments));
        }
        var bytewise=new EdiLexer();foreach(byte value in bytes)bytewise.Feed([value]);bytewise.Feed([],true);
        Assert.Equal(baseline,Contract.Encode(bytewise.Segments));
        EdiSegment ftx=expected.Segments.Single(s=>s.Tag=="FTX");
        Assert.Equal("FTX+AAA+++TEST?'S PARTS ?+ SAMPLE??'",Encoding.Latin1.GetString(bytes.AsSpan(ftx.Offset,ftx.Length)));
    }

    [Theory]
    [InlineData("UNT+12+M1'","UNT+11+M1'","UNT_COUNT")]
    [InlineData("UNT+12+M1'","UNT+12+M2'","UNT_REFERENCE")]
    [InlineData("UNZ+1+LAB0001'","UNZ+2+LAB0001'","UNZ_COUNT")]
    [InlineData("UNZ+1+LAB0001'","UNZ+1+OTHER'","UNZ_REFERENCE")]
    [InlineData("CNT+11:12'","CNT+11:11'","PACKAGE_TOTAL")]
    [InlineData("GID+1+12:CT'","GID+1+0:CT'","INTEGER_RANGE")]
    [InlineData("GID+1+12:CT'","GID+1+100001:CT'","INTEGER_RANGE")]
    [InlineData("KGM:125.500","KGM:0","MASS_RANGE")]
    [InlineData("KGM:125.500","KGM:1.2345","MASS_RANGE")]
    [InlineData("KGM:125.500","KGM:1e2","MASS_RANGE")]
    [InlineData("KGM:125.500","KGM:-1","MASS_RANGE")]
    [InlineData("KGM:125.500","KGM:1000000000","MASS_RANGE")]
    [InlineData("202611290500","202602300500","DATE_FORMAT")]
    [InlineData("202611290500","199911290500","DATE_FORMAT")]
    [InlineData("202611290500","210011290500","DATE_FORMAT")]
    [InlineData("LOC+11+YVR::3'","LOC+11+YYC::3'","SAME_ENDPOINT")]
    [InlineData("IFTMIN:D:01B:UN","IFTMIN:D:20B:UN","PROFILE_CODE")]
    [InlineData("UNOC:3","UNOA:3","PROFILE_CODE")]
    [InlineData("NAD+CZ+++LOCAL TEST SHIPPER'","XYZ+CZ+++LOCAL TEST SHIPPER'","SEGMENT_ORDER")]
    [InlineData("YYC::3","YYC::6","PROFILE_CODE")]
    [InlineData("BGM+610+FIXTURE-001+9'","BGM+610+FIXTURE-001+9+EXTRA'","FIELD_COUNT")]
    public void BadProfileInputsFailClosed(string before,string after,string error)
    {
        Inspection result=Inspect(Wire.Replace(before,after,StringComparison.Ordinal));
        Assert.False(result.Valid);Assert.Equal(error,Assert.Single(result.Diagnostics).Code);
        Assert.Null(result.Interchange);
    }

    [Theory]
    [InlineData("UNA:+.?","TRUNCATED_PREFIX")]
    [InlineData("UNB+X?","DANGLING_RELEASE")]
    [InlineData("UNB+X","UNTERMINATED_SEGMENT")]
    [InlineData("UNB+X?Q'","INVALID_RELEASE")]
    [InlineData("UNB+X\u0000'","CONTROL_BYTE")]
    [InlineData("UNB+X\n'","CONTROL_BYTE")]
    [InlineData("UNB+X\u0085'","CONTROL_BYTE")]
    [InlineData("UNA::.?' '","UNA_SYNTAX")]
    public void BrokenWireProducesBoundedDiagnostics(string wire,string code)
    {
        Inspection result=Inspect(wire);Assert.False(result.Valid);Assert.Equal(code,Assert.Single(result.Diagnostics).Code);
    }

    [Fact] public void LimitsAreCheckedBeforeUnboundedGrowth()
    {
        Assert.Equal("WIRE_LIMIT",Assert.Single(Inspect(new string('A',Contract.MaxBytes+1)).Diagnostics).Code);
        Assert.Equal("COMPONENT_LIMIT",Assert.Single(Inspect("FTX+"+new string('A',257)+"'").Diagnostics).Code);
        Assert.Equal("COMPONENT_COUNT",Assert.Single(Inspect("FTX+1:2:3:4:5:6:7:8:9'").Diagnostics).Code);
        Assert.Equal("ELEMENT_LIMIT",Assert.Single(Inspect("FTX+1+2+3+4+5+6+7+8+9'").Diagnostics).Code);
        Assert.Equal("SEGMENT_LIMIT",Assert.Single(Inspect(string.Concat(Enumerable.Repeat("AAA'",4097))).Diagnostics).Code);
    }

    [Fact] public void AlternativeSeparatorsAndJsonHaveTheSameCanonicalIdentity()
    {
        Inspection baseline=Inspect(Wire);Assert.True(baseline.Valid);
        byte[] alternate=CanonicalWriter.Write(baseline.Interchange!,true);
        Inspection other=new Inspector(Catalog).Inspect(alternate,"edifact");
        Inspection json=new Inspector(Catalog).Inspect(Encoding.UTF8.GetBytes(Contract.Encode(baseline.Interchange)),"json");
        Assert.True(other.Valid,Contract.Encode(other.Diagnostics));Assert.True(json.Valid,Contract.Encode(json.Diagnostics));
        Assert.Equal(baseline.CanonicalSha256,other.CanonicalSha256);Assert.Equal(baseline.CanonicalSha256,json.CanonicalSha256);
        Assert.NotEqual(baseline.WireSha256,other.WireSha256);Assert.NotEqual(other.WireSha256,json.WireSha256);
    }

    [Fact] public void JsonCannotSmuggleDuplicateUnknownNullOrUnsupportedCharacters()
    {
        string canonical=Contract.Encode(Inspect(Wire).Interchange!);
        foreach(string invalid in new[]{
            canonical.Replace("\"sender\":\"LOCAL_TEST_A\"","\"sender\":\"A\",\"sender\":\"B\""),
            canonical.Replace("\"sender\":\"LOCAL_TEST_A\"","\"sender\":null"),
            canonical.Replace("\"messages\":[","\"messages\":null,\"unexpected\":["),
            canonical.Replace("\"declaredPackages\":12","\"declaredPackages\":12.5"),
            canonical.Replace("LOCAL TEST SHIPPER","TEST \\uD83D\\uDE80"),
            canonical+" {}","null","[]","{}"})
        {
            Inspection result=new Inspector(Catalog).Inspect(Encoding.UTF8.GetBytes(invalid),"json");
            Assert.False(result.Valid);Assert.NotEmpty(result.Diagnostics);
        }
    }

    [Fact] public void UnknownAmbiguousAndClosedAirportsAreDistinctFromSyntaxFailure()
    {
        Inspection unknown=Inspect(Wire.Replace("YYC::3","ZZZ::3"));
        Assert.NotNull(unknown.Interchange);Assert.False(unknown.Valid);Assert.Equal("AIRPORT_UNKNOWN",Assert.Single(unknown.Diagnostics).Code);
        var ambiguous=new AirportCatalog([..Catalog.Airports,Catalog.Airports[0] with {Id=9999}],"unit");
        Assert.Equal("AIRPORT_AMBIGUOUS",Assert.Single(new Inspector(ambiguous).Inspect(Bytes(Wire),"edifact").Diagnostics).Code);
        var closed=new AirportCatalog([Catalog.Airports[0] with {Type="closed"},Catalog.Airports[1]],"unit");
        Assert.Equal("AIRPORT_TYPE",Assert.Single(new Inspector(closed).Inspect(Bytes(Wire),"edifact").Diagnostics).Code);
    }

    [Fact] public void BoundedRandomWireNeverEscapesTheDiagnosticContract()
    {
        var random=new Random(7412);var inspector=new Inspector(Catalog);
        for(int run=0;run<1500;run++)
        {
            var bytes=new byte[random.Next(0,500)];random.NextBytes(bytes);
            Inspection result=inspector.Inspect(bytes,"edifact");
            Assert.False(result.Valid);Assert.InRange(result.Diagnostics.Count,1,64);
        }
    }

    [Fact] public void TrailingDataAndWrongDeclaredDecimalMarkAreRejected()
    {
        Assert.Equal("TRAILING_SEGMENT",Assert.Single(Inspect(Wire+"\nAAA'").Diagnostics).Code);
        var parsed=Inspect(Wire).Interchange!;
        string alternate=Encoding.Latin1.GetString(CanonicalWriter.Write(parsed,true));
        Assert.Equal("DECIMAL_MARK",Assert.Single(Inspect(alternate.Replace("125,5","125.5")).Diagnostics).Code);
    }
}
