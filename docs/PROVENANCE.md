# Provenance and licences

## Public reference

The 86,402-row CSV is a pinned download from the **publisher's** [OurAirports data repository](https://github.com/davidmegginson/ourairports-data), commit **6ad5c76c6d890471a65c873b440adfff75befd54**. It was downloaded as a CSV, not scraped from airport pages. The included 3,369 Canadian records are a country-code subset of that full snapshot.

- [Exact CSV URL](https://raw.githubusercontent.com/davidmegginson/ourairports-data/6ad5c76c6d890471a65c873b440adfff75befd54/airports.csv)
- [Publisher source page](https://ourairports.com/data/)
- [Pinned publisher licence](https://github.com/davidmegginson/ourairports-data/blob/6ad5c76c6d890471a65c873b440adfff75befd54/LICENSE)
- [Local licence copy](../data/OURAIRPORTS-LICENSE.txt)
- [Machine-readable size, checksum and scope](../data/source-manifest.json)

The data is public domain under The Unlicense. The publisher does not warrant accuracy or fitness. The project imports ID, identifier, type, name, country, region, municipality, IATA, ICAO, latitude and longitude. It does not infer transport activity, freight availability or safety from those fields.

The source was retrieved over verified TLS from raw.githubusercontent.com. The main OurAirports website presented a local certificate validation problem during a metadata read; no data file from an unverified connection is used.

## Generated material

[Fixture manifest](../data/fixtures/manifest.json) lists each original test message, purpose, byte count and SHA-256. [Fixture generator](../scripts/make_fixtures.py) and the independent expected canonical record are included. Benchmark controls and request keys are generated per run. All sender, consignee, shipper and operator labels are local test identities.

Screenshots and video are captured from the real local Blazor app by [browser_check.py](../scripts/browser_check.py), with actual SQL writes and review. They are not mockups, reconstructed screenshots or evidence of employment. The MP4 is a format conversion of the original WebM capture.

## Toolchain

| Tool | Pin / source | Use and terms |
|---|---|---|
| .NET SDK | 10.0.404; official [release metadata](https://dotnetcli.blob.core.windows.net/dotnet/release-metadata/10.0/releases.json) | Local SDK archive SHA-512 verified before extraction; .NET's own licences and notices |
| SQL Server | Microsoft image digest below | Actual SQL Server Developer, local development/testing EULA; not MIT-licensed |
| Microsoft.Data.SqlClient | 8.0.0 | Exact direct version; NuGet lock files include content hashes |
| xUnit | 2.9.3; runner 4.0.1 | Automated C# tests |
| Microsoft.NET.Test.Sdk | 18.12.0 | Test host |
| Python | Local 3.13.17; CI selects 3.13 | Standard-library orchestration and independent oracle |
| Playwright | 1.58.0 | Real Chromium UI tests and captures |
| imageio-ffmpeg | 0.6.0 | FFmpeg binary used for WebM → H.264 MP4 conversion |

SQL image:

~~~text
mcr.microsoft.com/mssql/server@sha256:05644dad1266ca3d445d1e8f6d2ebb9a6a03df9a39376e0f7b48917356dca9d9
~~~

The measured engine version is recorded in each experiment (local run: 17.0.5065.9). [Microsoft's container guide](https://learn.microsoft.com/en-us/sql/linux/install-upgrade/quickstart-install-docker?view=sql-server-ver17) describes its development/testing deployment. Docker engine and virtual-machine behavior remain part of the host environment.

The optional [bootstrap script](../scripts/bootstrap_dotnet.py) contains exact Windows/Linux x64 SDK URLs and publisher SHA-512 values. Dependencies retain their own licences: [.NET](https://github.com/dotnet/runtime/blob/main/LICENSE.TXT), [SqlClient](https://github.com/dotnet/SqlClient/blob/main/LICENSE), [xUnit](https://github.com/xunit/xunit/blob/main/LICENSE), [Playwright](https://github.com/microsoft/playwright/blob/main/LICENSE), [imageio-ffmpeg](https://github.com/imageio/imageio-ffmpeg/blob/main/LICENSE) and the accompanying FFmpeg notices.

## Standards and job source

The [protocol guide](PROTOCOL.md) links the primary UNECE sources used to implement the selected fields. Complete ISO/UN standards text is not redistributed. No standards certification is implied.

The [job-source record](job-source.json) contains the official Descartes role URL, verification date, experience/location limits, compared candidates and implementation mapping. Descartes is a role reference only; the project is independent and contains no employer code.
