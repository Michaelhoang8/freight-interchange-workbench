using Freight.Core;
using Freight.Storage;

namespace Freight.Web;

public sealed class Ingress(Inspector inspector, ReceiptStore store) : IDisposable
{
    private readonly SemaphoreSlim permits = new(8, 8);
    public sealed class Busy : Exception;
    public async Task<Inspection> InspectAsync(byte[] bytes, string format)
    {
        if (!await permits.WaitAsync(0)) throw new Busy();
        try { return inspector.Inspect(bytes, format); }
        finally { permits.Release(); }
    }
    public async Task<(RecordedReceipt Recorded, ReceiptDetail Detail)> RecordAsync(string key, byte[] bytes, string format, CancellationToken cancellation = default)
    {
        if (!await permits.WaitAsync(0, cancellation)) throw new Busy();
        try
        {
            Inspection inspection = inspector.Inspect(bytes, format);
            RecordedReceipt recorded = await store.RecordAsync(key, bytes, inspection, cancellation);
            ReceiptDetail detail = await store.GetAsync(recorded.Id, cancellation) ?? throw new InvalidOperationException("Receipt disappeared");
            return (recorded, detail);
        }
        finally { permits.Release(); }
    }
    public void Dispose() => permits.Dispose();
}
