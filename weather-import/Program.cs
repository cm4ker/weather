using System.Globalization;
using CsvHelper;
using CsvHelper.Configuration;
using CsvHelper.Configuration.Attributes;
using Npgsql;
using NpgsqlTypes;

var csvPath = args.FirstOrDefault() ?? Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "omsk_weather_1940_2025.csv"));
var connectionString = Environment.GetEnvironmentVariable("WEATHER_DB")
    ?? Environment.GetEnvironmentVariable("ConnectionStrings__WeatherDb")
    ?? "Host=server.lan;Port=5432;Database=weather;Username=postgres;Password=postgres;Include Error Detail=true";

if (!File.Exists(csvPath))
{
    Console.Error.WriteLine($"CSV file not found: {csvPath}");
    return 1;
}

var sourceRows = ReadRows(csvPath);
Console.WriteLine($"Loaded {sourceRows.Count:N0} rows from {csvPath}");

var rows = sourceRows
    .GroupBy(row => row.Date)
    .Select(group => group.Last())
    .OrderBy(row => row.Date)
    .ToList();

var duplicateCount = sourceRows.Count - rows.Count;
if (duplicateCount > 0)
{
    Console.WriteLine($"Skipped {duplicateCount:N0} duplicate rows by date");
}

await EnsureDatabaseExistsAsync(connectionString);

await using var dataSource = new NpgsqlDataSourceBuilder(connectionString).Build();
await EnsureDatabaseObjectsAsync(dataSource);

await using var connection = await dataSource.OpenConnectionAsync();
await using var transaction = await connection.BeginTransactionAsync();

await using (var truncateCommand = new NpgsqlCommand("TRUNCATE TABLE weather.daily_weather", connection, transaction))
{
    await truncateCommand.ExecuteNonQueryAsync();
}

await using (var importer = await connection.BeginBinaryImportAsync(
                 """
                 COPY weather.daily_weather (
                     observation_date,
                     year,
                     month,
                     day,
                     temp_max_c,
                     temp_min_c,
                     temp_mean_c,
                     feels_max_c,
                     feels_min_c,
                     precip_mm,
                     rain_mm,
                     snowfall_cm,
                     wind_max_ms,
                     wind_gusts_ms,
                     wind_dir_deg,
                     solar_mjm2,
                     evapotransp_mm,
                     wmo_code,
                     wmo_desc
                 ) FROM STDIN (FORMAT BINARY)
                 """))
{
    foreach (var row in rows)
    {
        await importer.StartRowAsync();
        importer.Write(row.Date, NpgsqlDbType.Date);
        importer.Write(row.Year, NpgsqlDbType.Integer);
        importer.Write(row.Month, NpgsqlDbType.Integer);
        importer.Write(row.Day, NpgsqlDbType.Integer);
        WriteNullableDouble(importer, row.TempMaxC, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.TempMinC, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.TempMeanC, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.FeelsMaxC, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.FeelsMinC, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.PrecipMm, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.RainMm, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.SnowfallCm, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.WindMaxMs, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.WindGustsMs, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.WindDirDeg, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.SolarMJm2, NpgsqlDbType.Double);
        WriteNullableDouble(importer, row.EvapotranspMm, NpgsqlDbType.Double);
        WriteNullableInt(importer, row.WmoCode, NpgsqlDbType.Integer);
        importer.Write(row.WmoDesc ?? string.Empty, NpgsqlDbType.Text);
    }

    await importer.CompleteAsync();
}

await transaction.CommitAsync();
Console.WriteLine($"Imported {rows.Count:N0} rows into weather.daily_weather");
return 0;

static List<WeatherImportRow> ReadRows(string csvPath)
{
    using var reader = new StreamReader(csvPath);
    using var csv = new CsvReader(reader, new CsvConfiguration(CultureInfo.InvariantCulture)
    {
        MissingFieldFound = null,
        HeaderValidated = null,
        BadDataFound = null
    });

    csv.Context.RegisterClassMap<WeatherImportRowMap>();
    return csv.GetRecords<WeatherImportRow>().ToList();
}

static async Task EnsureDatabaseObjectsAsync(NpgsqlDataSource dataSource)
{
    const string sql = """
        create schema if not exists weather;

        create table if not exists weather.daily_weather (
            observation_date date primary key,
            year integer not null,
            month integer not null,
            day integer not null,
            temp_max_c double precision null,
            temp_min_c double precision null,
            temp_mean_c double precision null,
            feels_max_c double precision null,
            feels_min_c double precision null,
            precip_mm double precision null,
            rain_mm double precision null,
            snowfall_cm double precision null,
            wind_max_ms double precision null,
            wind_gusts_ms double precision null,
            wind_dir_deg double precision null,
            solar_mjm2 double precision null,
            evapotransp_mm double precision null,
            wmo_code integer null,
            wmo_desc text not null default ''
        );

        create index if not exists ix_daily_weather_year_month on weather.daily_weather (year, month);
        """;

    await using var command = dataSource.CreateCommand(sql);
    await command.ExecuteNonQueryAsync();
}

static async Task EnsureDatabaseExistsAsync(string connectionString)
{
    var builder = new NpgsqlConnectionStringBuilder(connectionString);
    var targetDatabase = builder.Database;

    if (string.IsNullOrWhiteSpace(targetDatabase))
    {
        throw new InvalidOperationException("Connection string must include a database name.");
    }

    var adminBuilder = new NpgsqlConnectionStringBuilder(connectionString)
    {
        Database = "postgres"
    };

    await using var connection = new NpgsqlConnection(adminBuilder.ConnectionString);
    await connection.OpenAsync();

    await using var existsCommand = new NpgsqlCommand("select 1 from pg_database where datname = @database", connection);
    existsCommand.Parameters.AddWithValue("database", targetDatabase);
    var exists = await existsCommand.ExecuteScalarAsync() is not null;

    if (exists)
    {
        return;
    }

    var quotedDatabaseName = QuoteIdentifier(targetDatabase);
    await using var createCommand = new NpgsqlCommand($"create database {quotedDatabaseName}", connection);
    await createCommand.ExecuteNonQueryAsync();
    Console.WriteLine($"Created database {targetDatabase}");
}

static string QuoteIdentifier(string identifier) =>
    $"\"{identifier.Replace("\"", "\"\"")}\"";

static void WriteNullableDouble(NpgsqlBinaryImporter importer, double? value, NpgsqlDbType dbType)
{
    if (value.HasValue)
    {
        importer.Write(value.Value, dbType);
        return;
    }

    importer.WriteNull();
}

static void WriteNullableInt(NpgsqlBinaryImporter importer, int? value, NpgsqlDbType dbType)
{
    if (value.HasValue)
    {
        importer.Write(value.Value, dbType);
        return;
    }

    importer.WriteNull();
}

public sealed class WeatherImportRow
{
    [Name("Date")]
    public DateOnly Date { get; set; }

    [Name("Year")]
    public int Year { get; set; }

    [Name("Month")]
    public int Month { get; set; }

    [Name("Day")]
    public int Day { get; set; }

    [Name("TempMaxC")]
    public double? TempMaxC { get; set; }

    [Name("TempMinC")]
    public double? TempMinC { get; set; }

    [Name("TempMeanC")]
    public double? TempMeanC { get; set; }

    [Name("FeelsMaxC")]
    public double? FeelsMaxC { get; set; }

    [Name("FeelsMinC")]
    public double? FeelsMinC { get; set; }

    [Name("PrecipMm")]
    public double? PrecipMm { get; set; }

    [Name("RainMm")]
    public double? RainMm { get; set; }

    [Name("SnowfallCm")]
    public double? SnowfallCm { get; set; }

    [Name("WindMaxMs")]
    public double? WindMaxMs { get; set; }

    [Name("WindGustsMs")]
    public double? WindGustsMs { get; set; }

    [Name("WindDirDeg")]
    public double? WindDirDeg { get; set; }

    [Name("SolarMJm2")]
    public double? SolarMJm2 { get; set; }

    [Name("EvapotranspMm")]
    public double? EvapotranspMm { get; set; }

    [Name("WmoCode")]
    public int? WmoCode { get; set; }

    [Name("WmoDesc")]
    public string? WmoDesc { get; set; }
}

public sealed class WeatherImportRowMap : ClassMap<WeatherImportRow>
{
    public WeatherImportRowMap()
    {
        AutoMap(CultureInfo.InvariantCulture);
        Map(row => row.Date).TypeConverterOption.Format("MM/dd/yyyy");
    }
}