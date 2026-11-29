using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.VisualBasic.FileIO;

namespace Freight.Core;

public sealed record Airport(long Id, string Ident, string Type, string Name, string Country, string Region,
    string Municipality, string Iata, string Icao, decimal Latitude, decimal Longitude);

public interface IAirportCatalog
{
    IReadOnlyList<Airport> Find(string iata);
}

public sealed class AirportCatalog : IAirportCatalog
{
    private readonly Dictionary<string, Airport[]> byIata;
    public IReadOnlyList<Airport> Airports { get; }
    public string SourceHash { get; }

    public AirportCatalog(IReadOnlyList<Airport> airports, string hash)
    {
        Airports = airports; SourceHash = hash;
        byIata = airports.Where(a => !string.IsNullOrEmpty(a.Iata)).GroupBy(a => a.Iata, StringComparer.Ordinal)
            .ToDictionary(g => g.Key, g => g.ToArray(), StringComparer.Ordinal);
    }
    public IReadOnlyList<Airport> Find(string iata) => byIata.TryGetValue(iata, out Airport[]? rows) ? rows : [];
    public static AirportCatalog Load(string dataDirectory)
    {
        using JsonDocument manifest = JsonDocument.Parse(File.ReadAllBytes(Path.Combine(dataDirectory, "source-manifest.json")));
        JsonElement metadata = manifest.RootElement;
        string path = Path.Combine(dataDirectory, "airports.csv");
        byte[] bytes = File.ReadAllBytes(path);
        string hash = Contract.Sha(bytes);
        if (bytes.Length != metadata.GetProperty("bytes").GetInt32() || hash != metadata.GetProperty("sha256").GetString())
            throw new InvalidDataException("Airport reference bytes do not match the pinned source manifest");
        if (bytes.Length > 20_000_000) throw new InvalidDataException("Airport reference exceeds supported size");
        var encoding = new UTF8Encoding(false, true);
        using var parser = new TextFieldParser(new StringReader(encoding.GetString(bytes)))
        {
            TextFieldType = FieldType.Delimited, HasFieldsEnclosedInQuotes = true, TrimWhiteSpace = false
        };
        parser.SetDelimiters(",");
        string[] header = parser.ReadFields() ?? throw new InvalidDataException("Airport file has no header");
        const string expected = "id,ident,type,name,latitude_deg,longitude_deg,elevation_ft,continent,iso_country,iso_region,municipality,scheduled_service,icao_code,iata_code,gps_code,local_code,home_link,wikipedia_link,keywords";
        if (string.Join(',', header) != expected) throw new InvalidDataException("Airport reference schema changed");
        var airports = new List<Airport>();
        var ids = new HashSet<long>();
        while (!parser.EndOfData)
        {
            string[] fields = parser.ReadFields() ?? throw new InvalidDataException("Empty airport row");
            if (fields.Length != header.Length || airports.Count >= 100_000) throw new InvalidDataException("Airport row shape or limit violated");
            if (!long.TryParse(fields[0], NumberStyles.None, CultureInfo.InvariantCulture, out long id) || id <= 0 || !ids.Add(id))
                throw new InvalidDataException("Airport identifier is invalid or repeated");
            if (!decimal.TryParse(fields[4], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal latitude)
                || !decimal.TryParse(fields[5], NumberStyles.AllowLeadingSign | NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out decimal longitude)
                || latitude is < -90 or > 90 || longitude is < -180 or > 180)
                throw new InvalidDataException("Airport coordinates are invalid");
            airports.Add(new Airport(id, fields[1], fields[2], fields[3], fields[8], fields[9], fields[10], fields[13], fields[12], latitude, longitude));
        }
        if (airports.Count != metadata.GetProperty("rows").GetInt32()
            || airports.Count(a => a.Country == "CA") != metadata.GetProperty("canada_rows").GetInt32())
            throw new InvalidDataException("Airport reference control totals differ from manifest");
        return new AirportCatalog(airports, hash);
    }
}
