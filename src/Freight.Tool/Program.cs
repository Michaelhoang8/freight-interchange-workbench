using System.Text.Json;
using Freight.Core;
using Freight.Storage;
using Microsoft.Data.SqlClient;

string root = Environment.GetEnvironmentVariable("FREIGHT_ROOT") ?? Directory.GetCurrentDirectory();
string Required(string name) => Environment.GetEnvironmentVariable(name) ?? throw new ArgumentException($"Set {name}; use scripts/lab.py for disposable local credentials");
if (args.Length == 0) throw new ArgumentException("Commands: init | inspect file [format] | slips | seed | totals | hold-transaction file key marker");
if (args[0] == "slips")
{
    // Six million numbers, with every slip in each. Takes about 20 seconds.
    var scores = CheckDigits.Kinds.AsParallel().AsOrdered().Select(CheckDigits.Try).ToList();
    await File.WriteAllTextAsync(Path.Combine(root, "wrong/results.json"), JsonSerializer.Serialize(scores, new JsonSerializerOptions(JsonSerializerDefaults.Web)) + "\n");
    return;
}
AirportCatalog catalog = AirportCatalog.Load(Path.Combine(root, "data"));
var inspector = new Inspector(catalog);
if (args[0] == "init")
{
    await DatabaseSetup.InitializeAsync(Required("FREIGHT_ADMIN_CONNECTION"), Required("FREIGHT_APP_PASSWORD"), catalog);
    Console.WriteLine(Contract.Encode(new { initialized = true, airports = catalog.Airports.Count, sourceHash = catalog.SourceHash }));
    return;
}
if (args[0] == "inspect")
{
    if (args.Length is < 2 or > 3) throw new ArgumentException("inspect file [edifact|json]");
    byte[] raw = await File.ReadAllBytesAsync(args[1]);
    string format = args.Length == 3 ? args[2] : Path.GetExtension(args[1]) == ".json" ? "json" : "edifact";
    Console.WriteLine(Contract.Encode(inspector.Inspect(raw, format)));
    return;
}
var store = new ReceiptStore(Required("FREIGHT_CONNECTION"), catalog.SourceHash);
if (args[0] == "totals")
{
    Console.WriteLine(Contract.Encode(await store.TotalsAsync())); return;
}
if (args[0] == "seed")
{
    string[] files = ["accepted.edi", "canonical.json", "wrong-count.edi", "unknown-airport.edi", "control-conflict.edi", "corrected.edi", "dangling-release.edi"];
    var results = new List<object>();
    foreach (string file in files)
    {
        byte[] raw = await File.ReadAllBytesAsync(Path.Combine(root, "data", "fixtures", file));
        string format = file.EndsWith(".json", StringComparison.Ordinal) ? "json" : "edifact";
        RecordedReceipt receipt = await store.RecordAsync("seed-v1:" + file, raw, inspector.Inspect(raw, format));
        ReceiptDetail detail = await store.GetAsync(receipt.Id) ?? throw new InvalidOperationException("Receipt disappeared");
        results.Add(new { file, receipt.Id, receipt.Replayed, detail.Receipt.State });
    }
    Console.WriteLine(Contract.Encode(new { fixtures = results, totals = await store.TotalsAsync() })); return;
}
if (args[0] == "hold-transaction")
{
    if (args.Length != 4) throw new ArgumentException("hold-transaction file key marker; explicit CLI drill only");
    byte[] raw = await File.ReadAllBytesAsync(args[1]);
    Inspection inspection = inspector.Inspect(raw, "edifact");
    if (!inspection.Valid) throw new InvalidDataException("The held-transaction drill requires a valid fixture");
    await using SqlConnection connection = store.Connection(); await connection.OpenAsync();
    await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync();
    RecordedReceipt receipt = await store.RecordAsync(args[2], raw, inspection, existingConnection: connection, existingTransaction: transaction);
    await using var sessionCommand = new SqlCommand("SELECT @@SPID", connection, transaction);
    int sessionId = Convert.ToInt32(await sessionCommand.ExecuteScalarAsync(), System.Globalization.CultureInfo.InvariantCulture);
    // The procedure's nested COMMIT does not commit this outer transaction. The marker is not an acceptance acknowledgement.
    await File.WriteAllTextAsync(args[3], Contract.Encode(new { uncommittedReceiptId = receipt.Id, key = args[2], transaction = "OPEN_UNCOMMITTED", processId = Environment.ProcessId, sessionId }));
    Console.WriteLine("Uncommitted transaction held; marker written."); Console.Out.Flush();
    await Task.Delay(Timeout.Infinite); return;
}
throw new ArgumentException("Unknown command");
