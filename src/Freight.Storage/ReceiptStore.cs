using System.Data;
using System.Text.Json;
using System.Text.RegularExpressions;
using Freight.Core;
using Microsoft.Data.SqlClient;

namespace Freight.Storage;

public sealed record ReceiptSummary(Guid Id, string RequestKey, string Format, string WireSha256, string? CanonicalSha256,
    string State, Guid? InterchangeId, DateTime RecordedAt, string ReviewState, string? ReviewedBy, string? ReviewNote, string Version);
public sealed record AuditEntry(long Sequence, string Action, string Actor, string Detail, DateTime RecordedAt);
public sealed record ReceiptDetail(ReceiptSummary Receipt, byte[] Raw, Interchange? Canonical, IReadOnlyList<Diagnostic> Diagnostics, IReadOnlyList<AuditEntry> Audit);
public sealed record RecordedReceipt(Guid Id, bool Replayed);

public sealed partial class ReceiptStore(string connectionString, string referenceHash)
{
    public SqlConnection Connection() => new(connectionString);

    public async Task<RecordedReceipt> RecordAsync(string key, byte[] raw, Inspection inspection, CancellationToken cancellation = default,
        SqlConnection? existingConnection = null, SqlTransaction? existingTransaction = null)
    {
        if (!RequestKeyPattern().IsMatch(key)) throw new ArgumentException("Request key must contain 1–80 letters, digits, underscores, dots, colons or hyphens");
        if (raw.Length > Contract.MaxBytes) throw new ArgumentException("Wire limit exceeded");
        if (Contract.Sha(raw) != inspection.WireSha256) throw new ArgumentException("Inspection is for different raw bytes");
        int attempts = existingConnection is null ? 3 : 1;
        for (int attempt = 0; ; attempt++)
        {
            await using SqlConnection? owned = existingConnection is null ? Connection() : null;
            SqlConnection connection = existingConnection ?? owned!;
            try
            {
                if (owned is not null) await connection.OpenAsync(cancellation);
                using var command = new SqlCommand("dbo.RecordReceipt", connection, existingTransaction) { CommandType = CommandType.StoredProcedure, CommandTimeout = 20 };
                command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = Guid.NewGuid();
                command.Parameters.Add("@RequestKey", SqlDbType.VarChar, 80).Value = key;
                command.Parameters.Add("@Format", SqlDbType.VarChar, 8).Value = inspection.Format;
                command.Parameters.Add("@WireHash", SqlDbType.Char, 64).Value = inspection.WireSha256;
                command.Parameters.Add("@RawPayload", SqlDbType.VarBinary, -1).Value = raw;
                command.Parameters.Add("@CanonicalHash", SqlDbType.Char, 64).Value = (object?)inspection.CanonicalSha256 ?? DBNull.Value;
                command.Parameters.Add("@CanonicalJson", SqlDbType.NVarChar, -1).Value = inspection.Interchange is null ? DBNull.Value : Contract.Encode(inspection.Interchange);
                command.Parameters.Add("@DiagnosticsJson", SqlDbType.NVarChar, -1).Value = Contract.Encode(inspection.Diagnostics);
                command.Parameters.Add("@Valid", SqlDbType.Bit).Value = inspection.Valid;
                command.Parameters.Add("@ReferenceHash", SqlDbType.Char, 64).Value = referenceHash;
                await using var rows = await command.ExecuteReaderAsync(cancellation);
                if (!await rows.ReadAsync(cancellation)) throw new InvalidDataException("SQL receipt procedure returned no identity");
                return new RecordedReceipt(rows.GetGuid(0), rows.GetBoolean(1));
            }
            catch (SqlException failure) when (cancellation.IsCancellationRequested)
            {
                // SqlClient can surface server attention/cancel as SqlException instead of TaskCanceledException.
                throw new OperationCanceledException("Receipt operation cancelled", failure, cancellation);
            }
            catch (SqlException failure) when (failure.Number is 1205 or 1222 or 51003 && attempt + 1 < attempts)
            {
                // Only bounded lock/deadlock retries. Ambiguous connection failures return to the caller with its stable request key.
                await Task.Delay(TimeSpan.FromMilliseconds(40 * (attempt + 1)), cancellation);
            }
        }
    }

    public async Task<IReadOnlyList<ReceiptSummary>> ListAsync(CancellationToken cancellation = default)
    {
        await using var connection = Connection(); await connection.OpenAsync(cancellation);
        using var command = new SqlCommand("dbo.ListReceipts", connection) { CommandType = CommandType.StoredProcedure };
        await using var rows = await command.ExecuteReaderAsync(cancellation);
        var receipts = new List<ReceiptSummary>();
        while (await rows.ReadAsync(cancellation)) receipts.Add(Summary(rows));
        return receipts;
    }

    public async Task<ReceiptDetail?> GetAsync(Guid id, CancellationToken cancellation = default)
    {
        await using var connection = Connection(); await connection.OpenAsync(cancellation);
        using var command = new SqlCommand("dbo.GetReceipt", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        await using var rows = await command.ExecuteReaderAsync(cancellation);
        if (!await rows.ReadAsync(cancellation)) return null;
        ReceiptSummary summary = Summary(rows);
        byte[] raw = (byte[])rows["RawPayload"];
        string? canonical = rows["CanonicalJson"] as string;
        var diagnostics = JsonSerializer.Deserialize<Diagnostic[]>((string)rows["DiagnosticsJson"], Contract.Json) ?? [];
        await rows.NextResultAsync(cancellation);
        var audit = new List<AuditEntry>();
        while (await rows.ReadAsync(cancellation)) audit.Add(new AuditEntry(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3), rows.GetDateTime(4)));
        return new ReceiptDetail(summary, raw, canonical is null ? null : JsonSerializer.Deserialize<Interchange>(canonical, Contract.Json), diagnostics, audit);
    }

    public async Task AcknowledgeAsync(Guid id, string version, string actor, string note, CancellationToken cancellation = default)
    {
        if (!VersionPattern().IsMatch(version) || !ActorPattern().IsMatch(actor) || string.IsNullOrWhiteSpace(note) || note.Length > 200)
            throw new ArgumentException("Review requires an eight-byte version, LOCAL_TEST_ actor and a note of 1–200 characters");
        await using var connection = Connection(); await connection.OpenAsync(cancellation);
        using var command = new SqlCommand("dbo.AcknowledgeQuarantine", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@Id", SqlDbType.UniqueIdentifier).Value = id;
        command.Parameters.Add("@ExpectedVersion", SqlDbType.Binary, 8).Value = Convert.FromHexString(version);
        command.Parameters.Add("@Actor", SqlDbType.VarChar, 40).Value = actor;
        command.Parameters.Add("@Note", SqlDbType.NVarChar, 200).Value = note;
        await command.ExecuteNonQueryAsync(cancellation);
    }

    public async Task<Dictionary<string, object?>> TotalsAsync(CancellationToken cancellation = default)
    {
        await using var connection = Connection(); await connection.OpenAsync(cancellation);
        using var command = new SqlCommand("dbo.ReadControlTotals", connection) { CommandType = CommandType.StoredProcedure };
        await using var rows = await command.ExecuteReaderAsync(cancellation);
        await rows.ReadAsync(cancellation);
        return Enumerable.Range(0, rows.FieldCount).ToDictionary(i => char.ToLowerInvariant(rows.GetName(i)[0]) + rows.GetName(i)[1..],
            i => rows.IsDBNull(i) ? null : rows.GetValue(i));
    }

    public async Task<IReadOnlyList<Airport>> FindAirportAsync(string iata, CancellationToken cancellation = default)
    {
        if (!AirportPattern().IsMatch(iata)) throw new ArgumentException("Expected three uppercase IATA letters");
        await using var connection = Connection(); await connection.OpenAsync(cancellation);
        using var command = new SqlCommand("dbo.FindAirport", connection) { CommandType = CommandType.StoredProcedure };
        command.Parameters.Add("@Iata", SqlDbType.VarChar, 20).Value = iata;
        await using var rows = await command.ExecuteReaderAsync(cancellation);
        var airports = new List<Airport>();
        while (await rows.ReadAsync(cancellation)) airports.Add(new Airport(rows.GetInt64(0), rows.GetString(1), rows.GetString(2), rows.GetString(3),
            rows.GetString(4), rows.GetString(5), rows.GetString(6), rows.GetString(7), rows.GetString(8), rows.GetDecimal(9), rows.GetDecimal(10)));
        return airports;
    }

    private static ReceiptSummary Summary(SqlDataReader row) => new((Guid)row["Id"], (string)row["RequestKey"], (string)row["Format"],
        (string)row["WireHash"], row["CanonicalHash"] as string, (string)row["State"], row["InterchangeId"] as Guid?,
        (DateTime)row["RecordedAt"], (string)row["ReviewState"], row["ReviewedBy"] as string, row["ReviewNote"] as string, Convert.ToHexStringLower((byte[])row["Version"]));
    [GeneratedRegex("\\A[A-Za-z0-9_.:-]{1,80}\\z")] private static partial Regex RequestKeyPattern();
    [GeneratedRegex("\\A[0-9a-f]{16}\\z")] private static partial Regex VersionPattern();
    [GeneratedRegex("\\ALOCAL_TEST_[A-Z0-9_]{1,29}\\z")] private static partial Regex ActorPattern();
    [GeneratedRegex("\\A[A-Z]{3}\\z")] private static partial Regex AirportPattern();
}
