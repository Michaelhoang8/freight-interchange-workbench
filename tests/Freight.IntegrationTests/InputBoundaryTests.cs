using Freight.Storage;
using Xunit;

namespace Freight.IntegrationTests;

public class InputBoundaryTests
{
    // An invalid connection string makes any attempted SQL access fail differently.
    // Input rejection must happen before a connection can be opened.
    private readonly ReceiptStore store = new("not a connection string", "unused");

    [Fact] public async Task TrailingNewlineInGeneratedPasswordIsRejectedBeforeSql()
        => Assert.StartsWith("Local app password must be", (await Assert.ThrowsAsync<ArgumentException>(() => DatabaseSetup.InitializeAsync("not a connection string", new string('A', 30) + "\n", null!))).Message);

    [Fact] public async Task TrailingNewlineInRequestKeyIsRejectedBeforeInspectionOrSql()
        => Assert.StartsWith("Request key must contain", (await Assert.ThrowsAsync<ArgumentException>(() => store.RecordAsync("test-key\n", [], null!))).Message);

    [Fact] public async Task TrailingNewlineInAirportIsRejectedBeforeSql()
        => Assert.Equal("Expected three uppercase IATA letters", (await Assert.ThrowsAsync<ArgumentException>(() => store.FindAirportAsync("YYC\n"))).Message);

    [Fact] public async Task TrailingNewlineInActorIsRejectedBeforeSql()
        => Assert.StartsWith("Review requires an eight-byte version", (await Assert.ThrowsAsync<ArgumentException>(() => store.AcknowledgeAsync(Guid.NewGuid(), "0000000000000001", "LOCAL_TEST_REVIEWER\n", "Fixture review"))).Message);

    [Fact] public async Task TrailingNewlineInVersionIsRejectedBeforeHexConversion()
        => Assert.StartsWith("Review requires an eight-byte version", (await Assert.ThrowsAsync<ArgumentException>(() => store.AcknowledgeAsync(Guid.NewGuid(), "0000000000000001\n", "LOCAL_TEST_REVIEWER", "Fixture review"))).Message);
}
