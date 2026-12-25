using System.Text.Json;
using Freight.Core;
using Freight.Storage;
using Freight.Web;
using Freight.Web.Components;
using Microsoft.Data.SqlClient;

string root = Environment.GetEnvironmentVariable("FREIGHT_ROOT") ?? Directory.GetCurrentDirectory();
int port = int.Parse(Environment.GetEnvironmentVariable("FREIGHT_PORT") ?? "8817", System.Globalization.CultureInfo.InvariantCulture);
if (port is < 1024 or > 65535) throw new ArgumentException("FREIGHT_PORT must be 1024–65535");
string connection = Environment.GetEnvironmentVariable("FREIGHT_CONNECTION") ?? throw new ArgumentException("Run python scripts/lab.py serve after start/init");
AirportCatalog catalog = AirportCatalog.Load(Path.Combine(root, "data"));
var builder = WebApplication.CreateBuilder(args);
if (builder.Environment.IsEnvironment("LocalLab")) builder.WebHost.UseStaticWebAssets();
builder.WebHost.UseUrls("http://127.0.0.1:" + port);
builder.WebHost.ConfigureKestrel(options => options.Limits.MaxRequestBodySize = Contract.MaxBytes);
builder.Logging.ClearProviders();
builder.Services.AddRazorComponents().AddInteractiveServerComponents(options => options.DetailedErrors = false);
builder.Services.AddSingleton(catalog);
builder.Services.AddSingleton(new Inspector(catalog));
builder.Services.AddSingleton(new ReceiptStore(connection, catalog.SourceHash));
builder.Services.AddSingleton<Ingress>();
builder.Services.AddSingleton(new ProjectFiles(Path.GetFullPath(root)));
var app = builder.Build();
app.Use(async (context, next) =>
{
    string host = "127.0.0.1:" + port;
    if (context.Request.Host.Value != host || (context.Request.Headers.Origin.Count > 0 && context.Request.Headers.Origin.ToString() != "http://" + host))
    {
        context.Response.StatusCode = 403; await context.Response.WriteAsJsonAsync(new { error = "Unexpected local Host or Origin" }); return;
    }
    context.Response.Headers.CacheControl = "no-store";
    context.Response.Headers.XContentTypeOptions = "nosniff";
    context.Response.Headers["Referrer-Policy"] = "no-referrer";
    context.Response.Headers.ContentSecurityPolicy = "default-src 'self'; script-src 'self'; style-src 'self'; img-src 'self' data:; connect-src 'self' ws://" + host + "; object-src 'none'; base-uri 'self'; frame-ancestors 'none'";
    try
    {
        if (context.Request.Path.StartsWithSegments("/api") && context.Request.Query.Count != 0)
            throw new ApiFailure(400, "API routes accept no query parameters");
        if (context.Request.Path.StartsWithSegments("/api") && context.Request.Method == "POST" &&
            (context.Request.Headers["X-Freight-Command"].Count != 1 || context.Request.Headers["X-Freight-Command"] != "1"))
            throw new ApiFailure(403, "Explicit command header required");
        await next();
    }
    catch (ApiFailure failure) { await Error(context, failure.Status, failure.Message); }
    catch (Ingress.Busy) { context.Response.Headers.RetryAfter = "1"; await Error(context, 429, "Ingress capacity reached; retry the same request key"); }
    catch (SqlException failure) when (failure.Number is 51001 or 51002) { await Error(context, 409, failure.Message); }
    catch (SqlException failure) when (failure.Number == 51000) { await Error(context, 400, failure.Message); }
    catch (SqlException) { await Error(context, 503, "SQL storage unavailable; retry the same request key"); }
    catch (BadHttpRequestException failure) { await Error(context, failure.StatusCode, "Request body is invalid or too large"); }
    catch (Exception failure) when (failure is ArgumentException or JsonException or ProfileFailure or FormatException)
    { await Error(context, 400, "Request differs from the documented contract"); }
});
app.MapGet("/wrong", (HttpContext context) =>
{
    // One file with its own script, style, fonts and numbers, and nothing from anywhere else.
    context.Response.Headers.ContentSecurityPolicy = "default-src 'none'; script-src 'unsafe-inline'; style-src 'unsafe-inline'; font-src data:; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
    return Results.File(Path.Combine(Path.GetFullPath(root), "wrong/index.html"), "text/html; charset=utf-8");
});
app.MapGet("/fonts/{name:regex(^(Shoulders|Barlow|BarlowBold)$)}", (string name) =>
    Results.File(Path.Combine(Path.GetFullPath(root), "wrong/page", name + ".woff2"), "font/woff2"));
app.UseStaticFiles();
app.MapStaticAssets();
app.UseAntiforgery();
app.MapGet("/api/health", async (ReceiptStore store) => Results.Json(new { status = "ready", totals = await store.TotalsAsync() }, Contract.Json));
app.MapGet("/api/receipts", async (ReceiptStore store) => Results.Json(await store.ListAsync(), Contract.Json));
app.MapGet("/api/receipts/{id:guid}", async (Guid id, ReceiptStore store) =>
    await store.GetAsync(id) is { } receipt ? Results.Json(receipt, Contract.Json) : Results.NotFound());
app.MapGet("/api/receipts/{id:guid}/raw", async (Guid id, ReceiptStore store) =>
    await store.GetAsync(id) is { } receipt ? Results.File(receipt.Raw, receipt.Receipt.Format == "edifact" ? "application/edifact" : "application/json", "receipt-" + id + (receipt.Receipt.Format == "edifact" ? ".edi" : ".json")) : Results.NotFound());
app.MapPost("/api/inspect", async (HttpRequest request, Ingress ingress) =>
    Results.Json(await ingress.InspectAsync(await ReadBody(request), Format(request)), Contract.Json));
app.MapPost("/api/receipts", async (HttpRequest request, Ingress ingress) =>
{
    var keys = request.Headers["Idempotency-Key"];
    if (keys.Count != 1) throw new ApiFailure(400, "One Idempotency-Key header is required");
    var result = await ingress.RecordAsync(keys[0]!, await ReadBody(request), Format(request), request.HttpContext.RequestAborted);
    return Results.Json(new { result.Recorded.Id, result.Recorded.Replayed, receipt = result.Detail.Receipt }, Contract.Json, statusCode: result.Recorded.Replayed ? 200 : 201);
});
app.MapPost("/api/receipts/{id:guid}/acknowledge", async (Guid id, HttpRequest request, ReceiptStore store) =>
{
    if (request.ContentType != "application/json") throw new ApiFailure(415, "Use application/json");
    using JsonDocument json = JsonDocument.Parse(await ReadBody(request));
    string[] expected = ["version", "actor", "note"];
    if (json.RootElement.ValueKind != JsonValueKind.Object) throw new ApiFailure(400, "Expected a review object");
    var properties = json.RootElement.EnumerateObject().ToArray();
    if (properties.Length != 3 || !properties.Select(p => p.Name).ToHashSet(StringComparer.Ordinal).SetEquals(expected)
        || properties.Any(p => p.Value.ValueKind != JsonValueKind.String)) throw new ApiFailure(400, "Review fields differ from contract");
    await store.AcknowledgeAsync(id, json.RootElement.GetProperty("version").GetString()!, json.RootElement.GetProperty("actor").GetString()!, json.RootElement.GetProperty("note").GetString()!, request.HttpContext.RequestAborted);
    return Results.Json(await store.GetAsync(id), Contract.Json);
});
app.MapGet("/api/airports/{iata}", async (string iata, ReceiptStore store) => Results.Json(await store.FindAirportAsync(iata), Contract.Json));
app.MapGet("/api/source", () => Results.File(Path.Combine(root, "data/source-manifest.json"), "application/json"));
app.MapGet("/api/evidence", () => File.Exists(Path.Combine(root, "docs/evidence/experiment.json"))
    ? Results.File(Path.Combine(root, "docs/evidence/experiment.json"), "application/json") : Results.NotFound());
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
Console.WriteLine("Freight interchange workbench http://127.0.0.1:" + port);
await app.RunAsync();

static string Format(HttpRequest request) => request.ContentType switch
{
    "application/edifact" => "edifact", "application/vnd.freight+json" => "json", _ => throw new ApiFailure(415, "Use application/edifact or application/vnd.freight+json")
};
static async Task<byte[]> ReadBody(HttpRequest request)
{
    if (request.Query.Count != 0) throw new ApiFailure(400, "This command accepts no query parameters");
    using var output = new MemoryStream(); byte[] buffer = new byte[8192];
    while (true)
    {
        int read = await request.Body.ReadAsync(buffer, request.HttpContext.RequestAborted); if (read == 0) break;
        if (output.Length + read > Contract.MaxBytes) throw new ApiFailure(413, "Request exceeds 128 KiB");
        output.Write(buffer, 0, read);
    }
    return output.ToArray();
}
static async Task Error(HttpContext context, int status, string message)
{
    if (context.Response.HasStarted) throw new InvalidOperationException("Response already started");
    context.Response.StatusCode = status;
    await context.Response.WriteAsJsonAsync(new { error = message }, Contract.Json);
}
public sealed class ApiFailure(int status, string message) : Exception(message) { public int Status { get; } = status; }
public sealed record ProjectFiles(string Root);
