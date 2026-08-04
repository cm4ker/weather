#:package CsvHelper@33.0.1

// Сборка суточного ряда по реальным наблюдениям метеостанции Омск (ВМО 28698)
// из четырёх независимых источников. В отличие от omsk_weather_1940_2025.csv
// (реанализ ERA5) здесь только измерения.
//
//   GHCNd     NOAA, суточные сводки станции RSM00028698, 1916 → 2025-08
//   rp5.ru    8-срочные синоптические наблюдения, 01.02.2005 → сегодня
//   Meteostat агрегат (GHCN + ISD), 1916 → ~2026-03
//   ISD-Lite  NOAA, почасовые сводки 286980-99999, 1932 → 2025-08
//
// Приоритет: GHCNd → rp5 → Meteostat → ISD-Lite. Источник каждого значения
// пишется в колонки Src*, чтобы склейку можно было проверить.

using System.Globalization;
using System.IO.Compression;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using CsvHelper;
using CsvHelper.Configuration;

const int    WmoId  = 28698;
const string GhcnId = "RSM00028698";
const string IsdId  = "286980-99999";
const string Output = "omsk_station_1916_2026.csv";
const string Cache  = "cache";

var Today     = DateOnly.FromDateTime(DateTime.Today);
var StartDate = new DateOnly(1916, 1, 1);

Directory.CreateDirectory(Cache);

var handler = new HttpClientHandler { CookieContainer = new CookieContainer(), AutomaticDecompression = DecompressionMethods.All };
using var http = new HttpClient(handler) { Timeout = TimeSpan.FromMinutes(3) };
http.DefaultRequestHeaders.Add("User-Agent",
    "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126 Safari/537.36");

var days = new SortedDictionary<DateOnly, Day>();

await LoadGhcnd();
await LoadRp5();
await LoadMeteostat();
await LoadIsdLite();

Report();
Write();

// ── GHCNd ───────────────────────────────────────────────────────────────────
async Task LoadGhcnd()
{
    Section("GHCNd (NOAA)");
    var path = Path.Combine(Cache, "ghcnd.csv");
    await Download($"https://www.ncei.noaa.gov/data/global-historical-climatology-network-daily/access/{GhcnId}.csv", path);

    using var rdr = new StreamReader(path);
    using var csv = new CsvReader(rdr, new CsvConfiguration(CultureInfo.InvariantCulture) { MissingFieldFound = null, BadDataFound = null });
    csv.Read(); csv.ReadHeader();

    int n = 0, rejected = 0;
    while (csv.Read())
    {
        if (!DateOnly.TryParse(csv.GetField("DATE"), CultureInfo.InvariantCulture, out var date)) continue;
        var d = Get(date);
        // GHCNd хранит температуру и осадки в десятых долях, глубину снега в мм
        d.Set(f => f.Mean,      Tenths(csv, "TAVG"), Src.Ghcnd);
        d.Set(f => f.Min,       Tenths(csv, "TMIN"), Src.Ghcnd);
        d.Set(f => f.Max,       Tenths(csv, "TMAX"), Src.Ghcnd);
        d.Set(f => f.Precip,    Tenths(csv, "PRCP"), Src.Ghcnd);
        d.Set(f => f.SnowDepth, Int(csv, "SNWD") / 10.0, Src.Ghcnd);
        n++;
    }

    Console.WriteLine($"  строк: {n:N0}, забраковано по флагу качества: {rejected:N0} значений");

    double? Tenths(CsvReader c, string field) => Int(c, field) / 10.0;

    double? Int(CsvReader c, string field)
    {
        var raw = c.TryGetField<string>(field, out var v) ? v?.Trim() : null;
        if (!double.TryParse(raw, NumberStyles.Integer, CultureInfo.InvariantCulture, out var x)) return null;

        // Атрибуты идут как MFLAG,QFLAG,SFLAG. Непустой QFLAG означает, что
        // значение не прошло контроль качества NOAA, — такие не берём.
        var attrs = (c.TryGetField<string>(field + "_ATTRIBUTES", out var a) ? a : null)?.Split(',');
        if (attrs is { Length: > 1 } && attrs[1].Trim().Length > 0) { rejected++; return null; }

        return x;
    }
}

// ── rp5.ru ──────────────────────────────────────────────────────────────────
async Task LoadRp5()
{
    Section("rp5.ru (8-срочные наблюдения)");
    const string referer = "https://rp5.ru/%D0%90%D1%80%D1%85%D0%B8%D0%B2_%D0%BF%D0%BE%D0%B3%D0%BE%D0%B4%D1%8B_%D0%B2_%D0%9E%D0%BC%D1%81%D0%BA%D0%B5";

    // сессионная кука ставится при заходе на страницу архива
    try { await http.GetStringAsync(referer); } catch { }

    for (int year = 2005; year <= Today.Year; year++)
    {
        var path = Path.Combine(Cache, $"rp5-{year}.csv.gz");
        if (!File.Exists(path))
        {
            var from = year == 2005 ? new DateOnly(2005, 2, 1) : new DateOnly(year, 1, 1);
            var to   = year == Today.Year ? Today : new DateOnly(year, 12, 31);
            if (!await FetchRp5Year(from, to, referer, path))
            {
                Console.WriteLine($"  {year}: не удалось получить файл, пропускаю");
                continue;
            }
        }
        Console.WriteLine($"  {year}: {ParseRp5(path):N0} суток");
    }
}

async Task<bool> FetchRp5Year(DateOnly from, DateOnly to, string referer, string path)
{
    var body = new FormUrlEncodedContent(new Dictionary<string, string>
    {
        ["wmo_id"]  = WmoId.ToString(),
        ["a_date1"] = from.ToString("dd.MM.yyyy"),
        ["a_date2"] = to.ToString("dd.MM.yyyy"),
        ["f_ed3"] = "6", ["f_ed4"] = "6", ["f_ed5"] = "27",
        ["f_pe"] = "1", ["f_pe1"] = "2", ["lng_id"] = "2",
    });

    for (int attempt = 1; attempt <= 4; attempt++)
    {
        try
        {
            using var req = new HttpRequestMessage(HttpMethod.Post, "https://rp5.ru/responses/reFileSynop.php") { Content = body };
            req.Headers.Add("X-Requested-With", "XMLHttpRequest");
            req.Headers.Referrer = new Uri(referer);
            var html = await (await http.SendAsync(req)).Content.ReadAsStringAsync();

            var link = Regex.Match(html, @"https://\S+?\.csv\.gz").Value;
            if (link.Length == 0) continue;

            using var get = new HttpRequestMessage(HttpMethod.Get, link);
            get.Headers.Referrer = new Uri(referer);
            var bytes = await (await http.SendAsync(get)).Content.ReadAsByteArrayAsync();
            if (bytes.Length < 1024) continue;

            await File.WriteAllBytesAsync(path, bytes);
            return true;
        }
        catch { await Task.Delay(TimeSpan.FromSeconds(attempt * 3)); }
    }
    return false;
}

int ParseRp5(string path)
{
    using var gz  = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
    using var rdr = new StreamReader(gz, Encoding.UTF8);

    // шапка: 6 строк комментариев, затем заголовок с разделителем ';'
    while (rdr.Peek() == '#') rdr.ReadLine();

    using var csv = new CsvReader(rdr, new CsvConfiguration(CultureInfo.InvariantCulture)
    {
        Delimiter = ";", MissingFieldFound = null, BadDataFound = null,
    });
    csv.Read(); csv.ReadHeader();

    // срочные значения копим по дате, суточные величины считаем после разбора файла
    var terms = new Dictionary<DateOnly, Terms>();

    while (csv.Read())
    {
        if (!DateTime.TryParseExact(csv.GetField(0), "dd.MM.yyyy HH:mm", CultureInfo.InvariantCulture, DateTimeStyles.None, out var ts)) continue;

        var date = DateOnly.FromDateTime(ts);
        if (!terms.TryGetValue(date, out var t)) terms[date] = t = new Terms();

        int hour = ts.Hour;
        if (Num(csv, "T")   is { } temp) t.Temps.Add(temp);
        if (Num(csv, "Tn")  is { } tn)   t.Mins.Add(tn);
        if (Num(csv, "Tx")  is { } tx)   t.Maxs[hour] = tx;
        if (Num(csv, "P")   is { } p)    t.Pressures.Add(p * 1.3332239);  // мм рт. ст. → гПа
        if (Num(csv, "Ff")  is { } w)    t.Winds.Add(w);
        if (Num(csv, "sss") is { } snow) t.SnowDepth = snow;

        var rrr = Field(csv, "RRR");
        if (rrr.Length > 0)
            t.Rain[hour] = rrr.StartsWith("Осадков нет") || rrr.StartsWith("Следы")
                ? 0
                : Num(csv, "RRR") ?? 0;
    }

    foreach (var (date, t) in terms)
    {
        var d = Get(date);
        if (t.Temps.Count >= 6) d.Set(f => f.Mean, t.Temps.Average(), Src.Rp5);

        // Суточный минимум — по срочным Tn плюс самим замерам: Tn приходит
        // в 09 (с 2013 г.) либо в 12 ч, оба раза за предшествующие 12 часов.
        if (t.Mins.Count > 0) d.Set(f => f.Min, t.Mins.Concat(t.Temps).Min(), Src.Rp5);

        // Максимум — только вечерний срок (окно 09–21), иначе захватывается
        // прошедшая ночь и суточный ход завышается.
        var maxs = t.Maxs.Where(x => x.Key is 21 or 12).Select(x => x.Value).ToList();
        if (maxs.Count == 0) maxs = [.. t.Maxs.Values];
        if (maxs.Count > 0) d.Set(f => f.Max, maxs.Concat(t.Temps).Max(), Src.Rp5);

        // Осадки — две 12-часовые порции. До 2013 г. те же суммы дублировались
        // в сроках 00 и 12, поэтому суммировать все сроки подряд нельзя.
        d.Set(f => f.Precip, Sum(t.Rain, 9, 21) ?? Sum(t.Rain, 0, 12), Src.Rp5);

        d.Set(f => f.SnowDepth, t.SnowDepth, Src.Rp5);
        if (t.Pressures.Count > 0) d.Set(f => f.Pressure, Math.Round(t.Pressures.Average(), 1), Src.Rp5);
        if (t.Winds.Count > 0)     d.Set(f => f.Wind,     Math.Round(t.Winds.Max(), 1), Src.Rp5);
    }

    return terms.Count;

    static double? Sum(Dictionary<int, double> rain, int a, int b) =>
        rain.ContainsKey(a) || rain.ContainsKey(b)
            ? rain.GetValueOrDefault(a) + rain.GetValueOrDefault(b)
            : null;

    static string Field(CsvReader c, string name) =>
        (c.TryGetField<string>(name, out var v) ? v?.Trim() : null) ?? "";
    static double? Num(CsvReader c, string name) =>
        double.TryParse(Field(c, name), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : null;
}

// ── Meteostat ───────────────────────────────────────────────────────────────
async Task LoadMeteostat()
{
    Section("Meteostat (агрегат GHCN + ISD)");
    var path = Path.Combine(Cache, "meteostat.csv.gz");
    await Download($"https://bulk.meteostat.net/v2/daily/{WmoId}.csv.gz", path);

    using var gz  = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
    using var rdr = new StreamReader(gz);

    int n = 0;
    string? line;
    while ((line = rdr.ReadLine()) is not null)
    {
        // date,tavg,tmin,tmax,prcp,snow,wdir,wspd,wpgt,pres,tsun
        var f = line.Split(',');
        if (f.Length < 11 || !DateOnly.TryParse(f[0], CultureInfo.InvariantCulture, out var date)) continue;

        var d = Get(date);
        d.Set(x => x.Mean,      Num(f, 1), Src.Meteostat);
        d.Set(x => x.Min,       Num(f, 2), Src.Meteostat);
        d.Set(x => x.Max,       Num(f, 3), Src.Meteostat);
        d.Set(x => x.Precip,    Num(f, 4), Src.Meteostat);
        // высоту снега у Meteostat не берём: это те же записи GHCNd, но уже без
        // флагов качества, поэтому через него просачивается брак
        d.Set(x => x.Wind,      Num(f, 7) / 3.6,  Src.Meteostat);   // км/ч → м/с
        d.Set(x => x.Pressure,  Num(f, 9), Src.Meteostat);
        n++;
    }
    Console.WriteLine($"  строк: {n:N0}");

    static double? Num(string[] f, int i) =>
        i < f.Length && double.TryParse(f[i], NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : null;
}

// ── ISD-Lite ────────────────────────────────────────────────────────────────
async Task LoadIsdLite()
{
    Section("ISD-Lite (NOAA, почасовые)");
    const int OmskUtcOffset = 6;
    var byDate = new Dictionary<DateOnly, List<double>>();
    int years = 0;

    for (int year = 1932; year <= Today.Year; year++)
    {
        var path = Path.Combine(Cache, $"isd-{year}.gz");
        if (!File.Exists(path) &&
            !await TryDownload($"https://www.ncei.noaa.gov/pub/data/noaa/isd-lite/{year}/{IsdId}-{year}.gz", path))
            continue;

        years++;
        using var gz  = new GZipStream(File.OpenRead(path), CompressionMode.Decompress);
        using var rdr = new StreamReader(gz);

        string? line;
        while ((line = rdr.ReadLine()) is not null)
        {
            var f = line.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (f.Length < 5) continue;
            if (!int.TryParse(f[4], out var raw) || raw == -9999) continue;

            var utc   = new DateTime(int.Parse(f[0]), int.Parse(f[1]), int.Parse(f[2]), int.Parse(f[3]), 0, 0);
            var local = DateOnly.FromDateTime(utc.AddHours(OmskUtcOffset));
            if (!byDate.TryGetValue(local, out var list)) byDate[local] = list = [];
            list.Add(raw / 10.0);
        }
    }

    foreach (var (date, temps) in byDate)
    {
        if (temps.Count < 8) continue;      // редкие сроки дают заниженный размах
        var d = Get(date);
        d.Set(f => f.Mean, Math.Round(temps.Average(), 1), Src.Isd);
        d.Set(f => f.Min,  temps.Min(), Src.Isd);
        d.Set(f => f.Max,  temps.Max(), Src.Isd);
    }
    Console.WriteLine($"  лет: {years}, суток с ≥8 сроками: {byDate.Count(x => x.Value.Count >= 8):N0}");
}

// ── Отчёт ───────────────────────────────────────────────────────────────────
void Report()
{
    Section("Сверка rp5 против GHCNd на перекрытии 2005–2018");
    foreach (var (name, pick) in new (string, Func<Day, Field>)[]
             { ("Tсред", d => d.Mean), ("Tмин", d => d.Min), ("Tмакс", d => d.Max), ("Осадки", d => d.Precip) })
    {
        var diffs = days
            .Where(kv => kv.Key.Year is >= 2005 and <= 2018)
            .Select(kv => pick(kv.Value))
            .Where(f => f.Ghcnd is not null && f.Rp5 is not null)
            .Select(f => f.Rp5!.Value - f.Ghcnd!.Value)
            .ToList();

        if (diffs.Count == 0) { Console.WriteLine($"  {name,-7} нет перекрытия"); continue; }
        var bias = diffs.Average();
        var rmse = Math.Sqrt(diffs.Average(x => x * x));
        Console.WriteLine($"  {name,-7} n={diffs.Count,6:N0}  смещение={bias,6:F2}  СКО={rmse,5:F2}  |Δ|>1: {diffs.Count(x => Math.Abs(x) > 1) * 100.0 / diffs.Count,5:F1}%");
    }

    Section("Покрытие по десятилетиям (доля суток со значением)");
    Console.WriteLine("  период       суток   Tсред   Tмин   Tмакс  осадки");
    var first = days.Keys.Min();
    var last  = days.Keys.Max();
    foreach (var g in days.GroupBy(kv => kv.Key.Year / 10 * 10))
    {
        var v = g.Select(kv => kv.Value).ToList();
        // ожидаемое число суток считаем только внутри фактического охвата ряда
        var from = Max(new DateOnly(g.Key, 1, 1), first);
        var to   = Min(new DateOnly(g.Key + 9, 12, 31), last);
        int expected = to.DayNumber - from.DayNumber + 1;
        Console.WriteLine($"  {g.Key}-е  {v.Count,6:N0}  {Pct(v, d => d.Mean),6}  {Pct(v, d => d.Min),6}  {Pct(v, d => d.Max),6}  {Pct(v, d => d.Precip),6}"
                        + (v.Count < expected ? $"   пропущено суток: {expected - v.Count}" : ""));
    }

    Section("Оставшиеся пропуски (нет ни в одном источнике)");
    var missing = new List<DateOnly>();
    for (var d = StartDate; d <= days.Keys.Max(); d = d.AddDays(1))
        if (!days.ContainsKey(d)) missing.Add(d);

    if (missing.Count == 0) Console.WriteLine("  нет");
    else
    {
        foreach (var g in missing.GroupBy(d => (d.Year, d.Month)))
            Console.WriteLine($"  {g.Key.Year}-{g.Key.Month:00}: {g.Count()} суток");
        Console.WriteLine($"  всего: {missing.Count} суток");
        Console.WriteLine($"  из них после 1940 г.: {missing.Count(d => d.Year >= 1940)}");
    }

    static string Pct(List<Day> v, Func<Day, Field> pick) =>
        $"{v.Count(d => pick(d).Value is not null) * 100.0 / v.Count:F0}%";

    static DateOnly Max(DateOnly a, DateOnly b) => a > b ? a : b;
    static DateOnly Min(DateOnly a, DateOnly b) => a < b ? a : b;
}

// ── Запись ──────────────────────────────────────────────────────────────────
void Write()
{
    using var writer = new StreamWriter(Output, false, new UTF8Encoding(true));
    using var csv    = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture));

    csv.WriteHeader<StationRow>();
    csv.NextRecord();

    foreach (var (date, d) in days)
    {
        csv.WriteRecord(new StationRow
        {
            Date        = date,
            Year        = date.Year,
            Month       = date.Month,
            Day         = date.Day,
            TempMeanC   = Round(d.Mean.Value),
            TempMinC    = Round(d.Min.Value),
            TempMaxC    = Round(d.Max.Value),
            PrecipMm    = Round(d.Precip.Value),
            SnowDepthCm = Round(d.SnowDepth.Value),
            PressureHpa = Round(d.Pressure.Value),
            WindMaxMs   = Round(d.Wind.Value),
            SrcMean     = d.Mean.Source,
            SrcMin      = d.Min.Source,
            SrcMax      = d.Max.Source,
            SrcPrecip   = d.Precip.Source,
        });
        csv.NextRecord();
    }

    Section("Готово");
    Console.WriteLine($"  {Output}: {days.Count:N0} суток, {days.Keys.Min()} → {days.Keys.Max()}");

    static double? Round(double? x) => x is null ? null : Math.Round(x.Value, 1);
}

// ── Инфраструктура ──────────────────────────────────────────────────────────
Day Get(DateOnly date)
{
    if (!days.TryGetValue(date, out var d)) days[date] = d = new Day();
    return d;
}

async Task Download(string url, string path)
{
    if (File.Exists(path)) { Console.WriteLine($"  из кэша: {path}"); return; }
    Console.WriteLine($"  качаю: {url}");
    await File.WriteAllBytesAsync(path, await http.GetByteArrayAsync(url));
}

async Task<bool> TryDownload(string url, string path)
{
    try
    {
        using var resp = await http.GetAsync(url);
        if (!resp.IsSuccessStatusCode) return false;
        await File.WriteAllBytesAsync(path, await resp.Content.ReadAsByteArrayAsync());
        return true;
    }
    catch { return false; }
}

void Section(string title)
{
    Console.WriteLine();
    Console.WriteLine($"── {title} " + new string('─', Math.Max(0, 60 - title.Length)));
}

// ── Модель ──────────────────────────────────────────────────────────────────
enum Src { Ghcnd, Rp5, Meteostat, Isd }

// Значение вместе с источником; попытки записи от менее приоритетных
// источников сохраняются отдельно — на них строится сверка.
class Field
{
    public double? Value  { get; private set; }
    public string  Source { get; private set; } = "";
    public double? Ghcnd  { get; private set; }
    public double? Rp5    { get; private set; }

    public void Offer(double? value, Src src)
    {
        if (value is null) return;
        if (src == Src.Ghcnd) Ghcnd = value;
        if (src == Src.Rp5)   Rp5   = value;
        if (Value is not null) return;      // источники поступают по убыванию приоритета
        Value  = value;
        Source = src.ToString().ToLowerInvariant();
    }
}

class Day
{
    public Field Mean = new(), Min = new(), Max = new(), Precip = new(),
                 SnowDepth = new(), Pressure = new(), Wind = new();

    public void Set(Func<Day, Field> pick, double? value, Src src) => pick(this).Offer(value, src);
}

class Terms
{
    public List<double> Temps = [], Mins = [], Pressures = [], Winds = [];
    public Dictionary<int, double> Maxs = [];   // Tx по срокам наблюдения
    public Dictionary<int, double> Rain = [];   // RRR по срокам наблюдения
    public double? SnowDepth;
}

record StationRow
{
    public DateOnly Date        { get; init; }
    public int      Year        { get; init; }
    public int      Month       { get; init; }
    public int      Day         { get; init; }
    public double?  TempMeanC   { get; init; }
    public double?  TempMinC    { get; init; }
    public double?  TempMaxC    { get; init; }
    public double?  PrecipMm    { get; init; }
    public double?  SnowDepthCm { get; init; }
    public double?  PressureHpa { get; init; }
    public double?  WindMaxMs   { get; init; }
    public string   SrcMean     { get; init; } = "";
    public string   SrcMin      { get; init; } = "";
    public string   SrcMax      { get; init; } = "";
    public string   SrcPrecip   { get; init; } = "";
}
