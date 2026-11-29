using System.Text;
using Freight.Core;
using Freight.Storage;
using Microsoft.Data.SqlClient;
using Xunit;

namespace Freight.IntegrationTests;

/// <summary>No fallback or skipped mode: these tests require the real initialized SQL Server.</summary>
public class SqlBoundaryTests
{
    private readonly string root = Environment.GetEnvironmentVariable("FREIGHT_ROOT") ?? throw new InvalidOperationException("Run scripts/lab.py test; real SQL Server configuration is required");
    private readonly string connection = Environment.GetEnvironmentVariable("FREIGHT_CONNECTION") ?? throw new InvalidOperationException("FREIGHT_CONNECTION is required");
    private readonly string administrator = Environment.GetEnvironmentVariable("FREIGHT_ADMIN_CONNECTION") ?? throw new InvalidOperationException("FREIGHT_ADMIN_CONNECTION is required");
    private readonly AirportCatalog catalog;
    private readonly Inspector inspector;
    private readonly ReceiptStore store;

    public SqlBoundaryTests()
    {
        catalog=AirportCatalog.Load(Path.Combine(root,"data"));inspector=new Inspector(catalog);store=new ReceiptStore(connection,catalog.SourceHash);
    }
    private byte[] Wire(string control, bool invalid=false)
    {
        string text=Encoding.Latin1.GetString(File.ReadAllBytes(Path.Combine(root,"data/fixtures/accepted.edi"))).Replace("LAB0001",control,StringComparison.Ordinal);
        return Encoding.Latin1.GetBytes(invalid?text.Replace("UNT+12+M1","UNT+11+M1",StringComparison.Ordinal):text);
    }
    private static string Reference()=>"T"+Guid.NewGuid().ToString("N")[..12].ToUpperInvariant();
    private async Task<int> Count(string sql,string reference)
    {
        var builder=new SqlConnectionStringBuilder(administrator){InitialCatalog="FreightLab"};
        await using var db=new SqlConnection(builder.ConnectionString);await db.OpenAsync();
        using var query=new SqlCommand(sql,db);query.Parameters.AddWithValue("@reference",reference);
        return Convert.ToInt32(await query.ExecuteScalarAsync(),System.Globalization.CultureInfo.InvariantCulture);
    }

    [Fact] public async Task ConcurrentSameKeyDeliveryCreatesOneReceiptAndOneBusinessEffect()
    {
        string reference=Reference(),key="unit-same:"+reference;byte[] raw=Wire(reference);Inspection inspection=inspector.Inspect(raw,"edifact");
        Assert.True(inspection.Valid);
        var results=await Task.WhenAll(Enumerable.Range(0,24).Select(_=>store.RecordAsync(key,raw,inspection)));
        Assert.Single(results.Select(x=>x.Id).Distinct());Assert.Equal(23,results.Count(x=>x.Replayed));
        Assert.Equal(1,await Count("SELECT COUNT(*) FROM dbo.Interchanges WHERE ControlReference=@reference",reference));
        Assert.Equal(2,await Count("SELECT COUNT(*) FROM dbo.Shipments s JOIN dbo.Interchanges i ON s.InterchangeId=i.Id WHERE i.ControlReference=@reference",reference));
        ReceiptDetail saved=(await store.GetAsync(results[0].Id))!;
        Assert.Equal("Accepted",saved.Receipt.State);Assert.Single(saved.Audit);Assert.Equal(raw,saved.Raw);
        Assert.Equal("SAMPLE'S PARTS + CAFÉ? TEST ONLY",saved.Canonical!.Messages[0].Goods[0].Description);
    }

    [Fact] public async Task DifferentWireFormatsDeduplicateByCanonicalIdentityUnderContention()
    {
        string reference=Reference();byte[] raw=Wire(reference);Inspection baseline=inspector.Inspect(raw,"edifact");
        byte[] json=Encoding.UTF8.GetBytes(Contract.Encode(baseline.Interchange));Inspection normalized=inspector.Inspect(json,"json");
        Assert.Equal(baseline.CanonicalSha256,normalized.CanonicalSha256);
        var responses=await Task.WhenAll(Enumerable.Range(0,16).Select(i=>store.RecordAsync("unit-business:"+reference+":"+i,
            i%2==0?raw:json,i%2==0?baseline:normalized)));
        var saved=await Task.WhenAll(responses.Select(result=>store.GetAsync(result.Id)));
        Assert.Equal(1,saved.Count(x=>x!.Receipt.State=="Accepted"));Assert.Equal(15,saved.Count(x=>x!.Receipt.State=="Duplicate"));
        Assert.Single(saved.Select(x=>x!.Receipt.InterchangeId).Distinct());
        Assert.Equal(2,await Count("SELECT COUNT(*) FROM dbo.Goods g JOIN dbo.Shipments s ON s.Id=g.ShipmentId JOIN dbo.Interchanges i ON i.Id=s.InterchangeId WHERE i.ControlReference=@reference",reference));
    }

    [Fact] public async Task RequestKeyConflictCannotOverwriteAndBusinessConflictIsQuarantined()
    {
        string reference=Reference(),key="unit-conflict:"+reference;byte[] raw=Wire(reference);Inspection baseline=inspector.Inspect(raw,"edifact");
        RecordedReceipt accepted=await store.RecordAsync(key,raw,baseline);
        byte[] different=Encoding.Latin1.GetBytes(Encoding.Latin1.GetString(raw).Replace("125.5","126.5",StringComparison.Ordinal));
        Inspection changed=inspector.Inspect(different,"edifact");Assert.True(changed.Valid);
        SqlException conflict=await Assert.ThrowsAsync<SqlException>(()=>store.RecordAsync(key,different,changed));Assert.Equal(51001,conflict.Number);
        RecordedReceipt quarantine=await store.RecordAsync(key+":changed",different,changed);
        ReceiptDetail held=(await store.GetAsync(quarantine.Id))!;
        Assert.Equal("Quarantined",held.Receipt.State);Assert.Null(held.Receipt.InterchangeId);
        Assert.Equal("CONTROL_REFERENCE_REUSE",Assert.Single(held.Diagnostics).Code);
        Assert.Equal(raw,(await store.GetAsync(accepted.Id))!.Raw);
        Assert.Equal(1,await Count("SELECT COUNT(*) FROM dbo.Interchanges WHERE ControlReference=@reference",reference));
    }

    [Fact] public async Task InvalidMessageReplayIsDurableWithoutCreatingShipments()
    {
        string reference=Reference(),key="unit-invalid:"+reference;byte[] raw=Wire(reference,true);Inspection inspection=inspector.Inspect(raw,"edifact");
        Assert.False(inspection.Valid);
        RecordedReceipt first=await store.RecordAsync(key,raw,inspection),second=await store.RecordAsync(key,raw,inspection);
        Assert.Equal(first.Id,second.Id);Assert.True(second.Replayed);
        ReceiptDetail held=(await store.GetAsync(first.Id))!;Assert.Equal("Quarantined",held.Receipt.State);Assert.Single(held.Audit);
        Assert.Equal("UNT_COUNT",Assert.Single(held.Diagnostics).Code);
        Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Interchanges WHERE ControlReference=@reference",reference));
    }

    [Fact] public async Task SqlConstraintFailureRollsBackEarlierInterchangeAndShipmentInserts()
    {
        string reference=Reference();byte[] raw=Wire(reference);Inspection valid=inspector.Inspect(raw,"edifact");
        Interchange before=valid.Interchange!;
        Shipment broken=before.Messages[0] with {Goods=[before.Messages[0].Goods[0] with {Packages=-1}]};
        Interchange deliberatelyInvalid=before with {Messages=[broken,before.Messages[1]]};
        Inspection injected=valid with {Interchange=deliberatelyInvalid,CanonicalSha256=Contract.CanonicalHash(deliberatelyInvalid)};
        SqlException failure=await Assert.ThrowsAsync<SqlException>(()=>store.RecordAsync("unit-rollback:"+reference,raw,injected));
        Assert.Equal(547,failure.Number);
        Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Interchanges WHERE ControlReference=@reference",reference));
        Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Receipts WHERE RequestKey='unit-rollback:'+@reference",reference));
        RecordedReceipt retry=await store.RecordAsync("unit-rollback:"+reference,raw,valid);
        Assert.Equal("Accepted",(await store.GetAsync(retry.Id))!.Receipt.State);
    }

    [Fact] public async Task ExactlyOneCompetingReviewCanAcknowledgeTheObservedVersion()
    {
        string reference=Reference();byte[] raw=Wire(reference,true);
        RecordedReceipt recorded=await store.RecordAsync("unit-review:"+reference,raw,inspector.Inspect(raw,"edifact"));
        ReceiptDetail before=(await store.GetAsync(recorded.Id))!;
        var outcomes=await Task.WhenAll(Enumerable.Range(0,12).Select(async i=>
        {
            try {await store.AcknowledgeAsync(recorded.Id,before.Receipt.Version,"LOCAL_TEST_REVIEWER"+i,"Fixture review "+i);return "won";}
            catch(SqlException failure) when(failure.Number==51002){return "conflict";}
        }));
        Assert.Equal(1,outcomes.Count(x=>x=="won"));Assert.Equal(11,outcomes.Count(x=>x=="conflict"));
        ReceiptDetail after=(await store.GetAsync(recorded.Id))!;
        Assert.Equal("Acknowledged",after.Receipt.ReviewState);Assert.NotEqual(before.Receipt.Version,after.Receipt.Version);
        Assert.Equal(before.Raw,after.Raw);Assert.Equal(2,after.Audit.Count);
    }

    [Fact] public async Task AppIdentityExecutesApprovedProceduresButCannotReadOrMutateTablesDirectly()
    {
        await using var db=store.Connection();await db.OpenAsync();
        foreach(string sql in new[]{"SELECT * FROM dbo.Receipts","DELETE FROM dbo.Receipts","UPDATE dbo.Airports SET Name='changed' WHERE Id=1973"})
        {
            using var query=new SqlCommand(sql,db);
            SqlException failure=await Assert.ThrowsAsync<SqlException>(async()=>await query.ExecuteNonQueryAsync());Assert.Equal(229,failure.Number);
        }
        Airport saved=Assert.Single(await store.FindAirportAsync("YYC"));Airport original=Assert.Single(catalog.Find("YYC"));Assert.Equal(original,saved);
        Assert.Empty(await store.FindAirportAsync("QQQ"));
        Assert.Equal(catalog.Airports.Count,(await store.TotalsAsync())["airports"]);
    }

    [Fact] public async Task CancellationWhileWaitingForRequestLockDoesNotCancelAnotherOwnersTransaction()
    {
        string reference=Reference(),key="unit-lock:"+reference;byte[] raw=Wire(reference);Inspection inspection=inspector.Inspect(raw,"edifact");
        await using var db=store.Connection();await db.OpenAsync();
        await using var transaction=(SqlTransaction)await db.BeginTransactionAsync();
        RecordedReceipt held=await store.RecordAsync(key,raw,inspection,existingConnection:db,existingTransaction:transaction);
        using var cancellation=new CancellationTokenSource(TimeSpan.FromMilliseconds(150));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(()=>store.RecordAsync(key,raw,inspection,cancellation.Token));
        Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Receipts WHERE RequestKey='unit-lock:'+@reference",reference));
        await transaction.CommitAsync();
        RecordedReceipt repeated=await store.RecordAsync(key,raw,inspection);Assert.Equal(held.Id,repeated.Id);Assert.True(repeated.Replayed);
    }

    [Fact] public async Task OuterTransactionRollbackHidesAllBusinessRowsUntilFinalCommit()
    {
        string reference=Reference(),key="unit-outer:"+reference;byte[] raw=Wire(reference);Inspection inspection=inspector.Inspect(raw,"edifact");
        await using var db=store.Connection();await db.OpenAsync();
        await using(var transaction=(SqlTransaction)await db.BeginTransactionAsync())
        {
            await store.RecordAsync(key,raw,inspection,existingConnection:db,existingTransaction:transaction);
            Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Interchanges WHERE ControlReference=@reference",reference));
            await transaction.RollbackAsync();
        }
        Assert.Equal(0,await Count("SELECT COUNT(*) FROM dbo.Receipts WHERE RequestKey='unit-outer:'+@reference",reference));
        RecordedReceipt retry=await store.RecordAsync(key,raw,inspection);Assert.False(retry.Replayed);
    }
}
