#:package CsvHelper@33.0.1

using System.Globalization;
using System.Text;
using System.Text.Json;
using CsvHelper;
using CsvHelper.Configuration;

const double Lat      = 54.9885;
const double Lon      = 73.3242;
const string Output   = "omsk_weather_1940_2025.csv";

var StartDate = new DateOnly(1940, 1, 1);
var EndDate   = DateOnly.FromDateTime(DateTime.Today.AddDays(-1));

var Variables = new[]
{
    "temperature_2m_max", "temperature_2m_min", "temperature_2m_mean",
    "apparent_temperature_max", "apparent_temperature_min",
    "precipitation_sum", "rain_sum", "snowfall_sum",
    "windspeed_10m_max", "windgusts_10m_max", "winddirection_10m_dominant",
    "shortwave_radiation_sum", "et0_fao_evapotranspiration",
    "weathercode",
};

var WmoDesc = new Dictionary<int, string>
{
    [0]="Ясно",[1]="Преим. ясно",[2]="Перем. облачность",[3]="Пасмурно",
    [45]="Туман",[48]="Ледяной туман",
    [51]="Изморось сл.",[53]="Изморось ум.",[55]="Изморось сил.",
    [61]="Дождь сл.",[63]="Дождь ум.",[65]="Дождь сил.",
    [71]="Снег сл.",[73]="Снег ум.",[75]="Снег сил.",[77]="Снеж. зёрна",
    [80]="Ливень сл.",[81]="Ливень ум.",[82]="Ливень сил.",
    [85]="Снегопад сл.",[86]="Снегопад сил.",
    [95]="Гроза",[96]="Гроза с градом",[99]="Гроза с сил. градом",
};

// ── Генерируем все недели ───────────────────────────────────────────────────
var allWeeks = new List<(DateOnly From, DateOnly To)>();
var cur = StartDate;
while (cur <= EndDate)
{
    var to = cur.AddDays(6);
    if (to > EndDate) to = EndDate;
    allWeeks.Add((cur, to));
    cur = cur.AddDays(7);
}

// ── Читаем уже скачанные даты ───────────────────────────────────────────────
var doneDates = new HashSet<DateOnly>();
bool fileExists = File.Exists(Output);

if (fileExists && new FileInfo(Output).Length > 0)
{
    Console.WriteLine($"Файл найден, читаю скачанные даты...");
    using var rdr    = new StreamReader(Output, new UTF8Encoding(true));
    using var csvRdr = new CsvReader(rdr, new CsvConfiguration(CultureInfo.InvariantCulture));
    csvRdr.Read(); csvRdr.ReadHeader();
    while (csvRdr.Read())
    {
        var raw = csvRdr.GetField("Date");
        // CsvHelper пишет даты в формате MM/dd/yyyy (InvariantCulture)
        if (DateOnly.TryParseExact(raw, "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var d))
            doneDates.Add(d);
    }
    Console.WriteLine($"  Скачано дат: {doneDates.Count:N0}");
}
else if (fileExists)
{
    Console.WriteLine("Файл пустой, начинаю сначала.");
    fileExists = false;
}

// Неделя считается скачанной, если её первый день уже есть в файле
var weeksToFetch = allWeeks.Where(w => !doneDates.Contains(w.From)).ToList();
int total = weeksToFetch.Count;

if (total == 0)
{
    Console.WriteLine("Всё уже скачано.");
    return;
}

Console.WriteLine($"Недель всего: {allWeeks.Count:N0}  |  осталось: {total:N0}");
Console.WriteLine();

// ── Открываем файл ──────────────────────────────────────────────────────────
bool needHeader = !fileExists || doneDates.Count == 0;
await using var writer = new StreamWriter(Output,
    append:   fileExists && doneDates.Count > 0,
    encoding: new UTF8Encoding(encoderShouldEmitUTF8Identifier: needHeader));
await using var csvOut = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture));

if (needHeader)
{
    csvOut.WriteHeader<WeatherRow>();
    await csvOut.NextRecordAsync();
}

// ── HTTP ────────────────────────────────────────────────────────────────────
using var http = new HttpClient { Timeout = TimeSpan.FromSeconds(30) };

int done      = 0;
int totalRows = 0;

foreach (var (from, to) in weeksToFetch)
{
    int attempt = 0;
    List<WeatherRow>? rows = null;

    while (attempt < 5)
    {
        attempt++;
        try
        {
            var url = BuildUrl(from.ToString("yyyy-MM-dd"), to.ToString("yyyy-MM-dd"));
            using var resp = await http.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            resp.EnsureSuccessStatusCode();
            var json = await resp.Content.ReadAsStringAsync();
            using var doc = JsonDocument.Parse(json);
            rows = BuildRows(doc.RootElement);
            break;
        }
        catch (Exception ex) when (attempt < 5)
        {
            PrintLine($"[{from}] попытка {attempt}/5: {ex.Message[..Math.Min(60, ex.Message.Length)]}", ConsoleColor.Yellow);
            await Task.Delay(TimeSpan.FromSeconds(attempt * 2));
        }
    }

    if (rows is null)
    {
        PrintLine($"[{from}] пропускаю неделю", ConsoleColor.Red);
        done++; DrawProgress(done, total, from, totalRows);
        continue;
    }

    foreach (var row in rows)
    {
        csvOut.WriteRecord(row);
        await csvOut.NextRecordAsync();
    }
    await writer.FlushAsync();

    totalRows += rows.Count;
    done++;
    DrawProgress(done, total, from, totalRows);
}

Console.WriteLine();
Console.WriteLine($"\n✓ Готово: {Output}");
Console.WriteLine($"  Строк записано: {totalRows:N0}");

// ── Helpers ─────────────────────────────────────────────────────────────────
string BuildUrl(string from, string to) =>
    "https://archive-api.open-meteo.com/v1/archive?" +
    $"latitude={Lat.ToString(CultureInfo.InvariantCulture)}" +
    $"&longitude={Lon.ToString(CultureInfo.InvariantCulture)}" +
    $"&start_date={from}&end_date={to}" +
    $"&daily={string.Join(",", Variables)}" +
    "&timezone=Asia%2FOmsk&wind_speed_unit=ms";

double? GetDouble(JsonElement arr, int i) =>
    arr.ValueKind == JsonValueKind.Array && arr[i].ValueKind != JsonValueKind.Null
        ? arr[i].GetDouble() : null;

List<WeatherRow> BuildRows(JsonElement root)
{
    if (!root.TryGetProperty("daily", out var d)) return [];
    var times  = d.GetProperty("time");
    int count  = times.GetArrayLength();
    var list   = new List<WeatherRow>(count);

    var tempMax   = d.GetProperty("temperature_2m_max");
    var tempMin   = d.GetProperty("temperature_2m_min");
    var tempMean  = d.GetProperty("temperature_2m_mean");
    var feelsMax  = d.GetProperty("apparent_temperature_max");
    var feelsMin  = d.GetProperty("apparent_temperature_min");
    var precip    = d.GetProperty("precipitation_sum");
    var rain      = d.GetProperty("rain_sum");
    var snow      = d.GetProperty("snowfall_sum");
    var windMax   = d.GetProperty("windspeed_10m_max");
    var windGust  = d.GetProperty("windgusts_10m_max");
    var windDir   = d.GetProperty("winddirection_10m_dominant");
    var solar     = d.GetProperty("shortwave_radiation_sum");
    var evap      = d.GetProperty("et0_fao_evapotranspiration");
    var wmoArr    = d.GetProperty("weathercode");

    for (int i = 0; i < count; i++)
    {
        var date = DateOnly.Parse(times[i].GetString()!);
        double? wmoRaw = GetDouble(wmoArr, i);
        int? wmo = wmoRaw.HasValue ? (int?)wmoRaw.Value : null;
        list.Add(new WeatherRow
        {
            Date          = date,
            Year          = date.Year,
            Month         = date.Month,
            Day           = date.Day,
            TempMaxC      = GetDouble(tempMax,  i),
            TempMinC      = GetDouble(tempMin,  i),
            TempMeanC     = GetDouble(tempMean, i),
            FeelsMaxC     = GetDouble(feelsMax, i),
            FeelsMinC     = GetDouble(feelsMin, i),
            PrecipMm      = GetDouble(precip,   i),
            RainMm        = GetDouble(rain,     i),
            SnowfallCm    = GetDouble(snow,     i),
            WindMaxMs     = GetDouble(windMax,  i),
            WindGustsMs   = GetDouble(windGust, i),
            WindDirDeg    = GetDouble(windDir,  i),
            SolarMJm2     = GetDouble(solar,    i),
            EvapotranspMm = GetDouble(evap,     i),
            WmoCode       = wmo,
            WmoDesc       = wmo.HasValue && WmoDesc.TryGetValue(wmo.Value, out var desc) ? desc : "",
        });
    }
    return list;
}

void DrawProgress(int done, int total, DateOnly week, int rows)
{
    const int W = 35;
    double pct    = (double)done / total;
    int    filled = (int)(W * pct);
    string bar    = new string('█', filled) + new string('░', W - filled);
    Console.Write($"\r[{bar}] {pct,5:P0}  {week}  строк: {rows,6:N0}   ");
}

void PrintLine(string msg, ConsoleColor color)
{
    Console.WriteLine();
    var prev = Console.ForegroundColor;
    Console.ForegroundColor = color;
    Console.WriteLine(msg);
    Console.ForegroundColor = prev;
}

record WeatherRow
{
    public DateOnly Date          { get; init; }
    public int      Year          { get; init; }
    public int      Month         { get; init; }
    public int      Day           { get; init; }
    public double?  TempMaxC      { get; init; }
    public double?  TempMinC      { get; init; }
    public double?  TempMeanC     { get; init; }
    public double?  FeelsMaxC     { get; init; }
    public double?  FeelsMinC     { get; init; }
    public double?  PrecipMm      { get; init; }
    public double?  RainMm        { get; init; }
    public double?  SnowfallCm    { get; init; }
    public double?  WindMaxMs     { get; init; }
    public double?  WindGustsMs   { get; init; }
    public double?  WindDirDeg    { get; init; }
    public double?  SolarMJm2     { get; init; }
    public double?  EvapotranspMm { get; init; }
    public int?     WmoCode       { get; init; }
    public string   WmoDesc       { get; init; } = "";
}