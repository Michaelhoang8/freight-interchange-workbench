using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Freight.Core;

public sealed record GoodsItem(int Number, int Packages, string Packaging, string Description, string GrossKg);
public sealed record Shipment(string Reference, string Document, string Issued, string Origin, string Destination,
    string Consignor, string Consignee, int DeclaredPackages, IReadOnlyList<GoodsItem> Goods);
public sealed record Interchange(string Profile, string Sender, string Recipient, string ControlReference,
    string Created, IReadOnlyList<Shipment> Messages);
public sealed record Diagnostic(string Code, string Message, int Offset, int Length, string? Segment = null);
public sealed record EdiComponent(string Value, int Offset, int Length);
public sealed record EdiElement(IReadOnlyList<EdiComponent> Components);
public sealed record EdiSegment(string Tag, IReadOnlyList<EdiElement> Elements, int Offset, int Length);
public sealed record Inspection(string Profile, string Format, string WireSha256, string? CanonicalSha256,
    Interchange? Interchange, IReadOnlyList<EdiSegment> Segments, IReadOnlyList<Diagnostic> Diagnostics, string? EdiPreview = null)
{
    public bool Valid => Interchange is not null && Diagnostics.Count == 0;
}

public sealed class ProfileFailure(Diagnostic diagnostic) : Exception(diagnostic.Message)
{
    public Diagnostic Diagnostic { get; } = diagnostic;
}

public static class Contract
{
    public const string Profile = "air-freight-iftmin-01b-v1";
    public const int MaxBytes = 131_072;
    public const int MaxMessages = 64;
    public const int MaxGoods = 32;
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        PropertyNameCaseInsensitive = false,
        MaxDepth = 20
    };
    public static string Encode<T>(T value) => JsonSerializer.Serialize(value, Json);
    public static string Sha(ReadOnlySpan<byte> bytes) => Convert.ToHexStringLower(SHA256.HashData(bytes));
    public static string CanonicalHash(Interchange interchange) => Sha(Encoding.UTF8.GetBytes(Encode(interchange)));
    public static ProfileFailure Fail(string code, string message, int offset = 0, int length = 1, string? segment = null)
        => new(new Diagnostic(code, message, offset, length, segment));
}
