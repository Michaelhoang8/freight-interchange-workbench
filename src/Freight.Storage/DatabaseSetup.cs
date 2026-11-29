using System.Data;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Freight.Core;
using Microsoft.Data.SqlClient;

namespace Freight.Storage;

public static partial class DatabaseSetup
{
    public static async Task InitializeAsync(string administratorConnection, string appPassword, AirportCatalog catalog, CancellationToken cancellation = default)
    {
        if (!PasswordPattern().IsMatch(appPassword)) throw new ArgumentException("Local app password must be a generated 20–100 character token");
        var masterBuilder = new SqlConnectionStringBuilder(administratorConnection) { InitialCatalog = "master" };
        await using var master = new SqlConnection(masterBuilder.ConnectionString);
        await master.OpenAsync(cancellation);
        await Execute(master, "IF DB_ID('FreightLab') IS NULL CREATE DATABASE FreightLab", null, cancellation);
        await Execute(master, "IF EXISTS(SELECT 1 FROM sys.databases WHERE name='FreightLab' AND is_read_committed_snapshot_on=0) ALTER DATABASE FreightLab SET READ_COMMITTED_SNAPSHOT ON", null, cancellation);
        await Execute(master, "IF EXISTS(SELECT 1 FROM sys.databases WHERE name='FreightLab' AND snapshot_isolation_state=0) ALTER DATABASE FreightLab SET ALLOW_SNAPSHOT_ISOLATION ON", null, cancellation);
        masterBuilder.InitialCatalog = "FreightLab";
        await using var connection = new SqlConnection(masterBuilder.ConnectionString);
        await connection.OpenAsync(cancellation);
        using var resource = Assembly.GetExecutingAssembly().GetManifestResourceStream("Freight.Storage.schema.sql") ?? throw new InvalidOperationException("Missing SQL schema resource");
        using var reader = new StreamReader(resource, Encoding.UTF8);
        string script = await reader.ReadToEndAsync(cancellation);
        string scriptHash = Contract.Sha(Encoding.UTF8.GetBytes(script));
        await using var transaction = (SqlTransaction)await connection.BeginTransactionAsync(cancellation);
        bool hasSchema = (int)(await Scalar(connection, "SELECT COUNT(*) FROM sys.tables WHERE name='SchemaVersion' AND schema_id=SCHEMA_ID('dbo')", transaction, cancellation))! == 1;
        if (!hasSchema)
        {
            int tables = (int)(await Scalar(connection, "SELECT COUNT(*) FROM sys.tables", transaction, cancellation))!;
            if (tables != 0) throw new InvalidOperationException("Refusing to adopt a nonempty unversioned FreightLab database");
            foreach (string batch in GoPattern().Split(script))
                if (!string.IsNullOrWhiteSpace(batch)) await Execute(connection, batch, transaction, cancellation);
            using var version = new SqlCommand("INSERT dbo.SchemaVersion VALUES(1,@hash)", connection, transaction);
            version.Parameters.Add("@hash", SqlDbType.Char, 64).Value = scriptHash;
            await version.ExecuteNonQueryAsync(cancellation);
        }
        else
        {
            using var version = new SqlCommand("SELECT Version,ScriptHash FROM dbo.SchemaVersion", connection, transaction);
            await using var rows = await version.ExecuteReaderAsync(cancellation);
            if (!await rows.ReadAsync(cancellation) || rows.GetInt32(0) != 1 || rows.GetString(1) != scriptHash || await rows.ReadAsync(cancellation))
                throw new InvalidOperationException("Database schema version or pinned migration script differs");
        }
        string? existing = await Scalar(connection, "SELECT SourceHash FROM dbo.ReferenceVersion WHERE Singleton=1", transaction, cancellation) as string;
        if (existing is null)
        {
            var table = new DataTable();
            table.Columns.Add("Id", typeof(long)); table.Columns.Add("Ident", typeof(string)); table.Columns.Add("AirportType", typeof(string));
            table.Columns.Add("Name", typeof(string)); table.Columns.Add("Country", typeof(string)); table.Columns.Add("Region", typeof(string));
            table.Columns.Add("Municipality", typeof(string)); table.Columns.Add("Iata", typeof(string)); table.Columns.Add("Icao", typeof(string));
            table.Columns.Add("Latitude", typeof(decimal)); table.Columns.Add("Longitude", typeof(decimal));
            foreach (Airport airport in catalog.Airports)
                table.Rows.Add(airport.Id, airport.Ident, airport.Type, airport.Name, airport.Country, airport.Region, airport.Municipality,
                    airport.Iata, airport.Icao, airport.Latitude, airport.Longitude);
            using var bulk = new SqlBulkCopy(connection, SqlBulkCopyOptions.CheckConstraints, transaction) { DestinationTableName = "dbo.Airports", BatchSize = 5000, BulkCopyTimeout = 120 };
            foreach (DataColumn column in table.Columns) bulk.ColumnMappings.Add(column.ColumnName, column.ColumnName);
            await bulk.WriteToServerAsync(table, cancellation);
            using var reference = new SqlCommand("INSERT dbo.ReferenceVersion(Singleton,SourceHash,AirportCount) VALUES(1,@hash,@count)", connection, transaction);
            reference.Parameters.Add("@hash", SqlDbType.Char, 64).Value = catalog.SourceHash;
            reference.Parameters.Add("@count", SqlDbType.Int).Value = catalog.Airports.Count;
            await reference.ExecuteNonQueryAsync(cancellation);
        }
        else if (existing != catalog.SourceHash || (int)(await Scalar(connection, "SELECT COUNT(*) FROM dbo.Airports", transaction, cancellation))! != catalog.Airports.Count)
            throw new InvalidOperationException("Existing airport reference differs; use a new disposable database");
        await transaction.CommitAsync(cancellation);

        // Only generated test credentials are interpolated, after a strict character allowlist. SQL data values use parameters.
        string login = $"IF SUSER_ID('FreightApp') IS NULL CREATE LOGIN FreightApp WITH PASSWORD='{appPassword}',CHECK_POLICY=OFF";
        await Execute(master, login, null, cancellation);
        await Execute(connection, "IF USER_ID('FreightApp') IS NULL CREATE USER FreightApp FOR LOGIN FreightApp", null, cancellation);
        foreach (string procedure in new[] { "RecordReceipt", "GetReceipt", "ListReceipts", "AcknowledgeQuarantine", "FindAirport", "ReadControlTotals" })
            await Execute(connection, $"GRANT EXECUTE ON dbo.{procedure} TO FreightApp", null, cancellation);
    }

    private static async Task Execute(SqlConnection connection, string sql, SqlTransaction? transaction, CancellationToken cancellation)
    {
        using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
        await command.ExecuteNonQueryAsync(cancellation);
    }
    private static async Task<object?> Scalar(SqlConnection connection, string sql, SqlTransaction? transaction, CancellationToken cancellation)
    {
        using var command = new SqlCommand(sql, connection, transaction) { CommandTimeout = 120 };
        return await command.ExecuteScalarAsync(cancellation);
    }
    [GeneratedRegex("^GO\\s*$", RegexOptions.Multiline | RegexOptions.IgnoreCase)] private static partial Regex GoPattern();
    [GeneratedRegex("\\A[A-Za-z0-9_!\\-]{20,100}\\z")] private static partial Regex PasswordPattern();
}
