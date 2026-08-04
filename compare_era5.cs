#:package CsvHelper@33.0.1

// Сверка реанализа ERA5 (omsk_weather_1940_2025.csv) с наблюдениями станции
// Омск (omsk_station_1916_2026.csv). Считает смещение, СКО и корреляцию по
// суткам, разрезы по десятилетиям и месяцам, тренды годовых средних.

using System.Globalization;
using System.Text;
using CsvHelper;
using CsvHelper.Configuration;

const string Era5File    = "omsk_weather_1940_2025.csv";
const string StationFile = "omsk_station_1916_2026.csv";
const string AnnualFile  = "era5_vs_station_annual.csv";
const string DailyFile   = "era5_vs_station_daily.csv";

var era5    = Load(Era5File,    "TempMeanC", "TempMinC", "TempMaxC", "PrecipMm");
var station = Load(StationFile, "TempMeanC", "TempMinC", "TempMaxC", "PrecipMm");

var pairs = era5.Keys.Intersect(station.Keys).OrderBy(d => d).ToList();
Section("Перекрытие");
Console.WriteLine($"  ERA5:    {era5.Count:N0} суток, {era5.Keys.Min()} → {era5.Keys.Max()}");
Console.WriteLine($"  станция: {station.Count:N0} суток, {station.Keys.Min()} → {station.Keys.Max()}");
Console.WriteLine($"  общих:   {pairs.Count:N0} суток, {pairs.Min()} → {pairs.Max()}");

var vars = new[] { ("Tсред", 0), ("Tмин", 1), ("Tмакс", 2), ("Осадки", 3) };

Section("Расхождение ERA5 − станция, весь период");
Console.WriteLine("  величина     n       смещение   СКО   корр.   |Δ|>3");
foreach (var (name, i) in vars)
{
    var d = Deltas(pairs, i);
    Console.WriteLine($"  {name,-8} {d.Count,7:N0}   {d.Bias,8:F2}  {d.Rmse,5:F2}  {d.Corr,6:F3}  {d.Big,5:F1}%");
}

Section("Смещение по десятилетиям");
Console.WriteLine("  период     Tсред    Tмин   Tмакс  осадки/год");
foreach (var g in pairs.GroupBy(d => d.Year / 10 * 10))
{
    var list = g.ToList();
    var years = list.Select(d => d.Year).Distinct().Count();
    var precip = Deltas(list, 3);
    Console.WriteLine($"  {g.Key}-е  {Deltas(list, 0).Bias,7:F2} {Deltas(list, 1).Bias,7:F2} {Deltas(list, 2).Bias,7:F2}"
                    + $" {precip.Bias * precip.Count / years,9:F0} мм");
}

Section("Смещение по месяцам");
Console.WriteLine("  месяц   Tсред    Tмин   Tмакс  осадки/мес");
foreach (var g in pairs.GroupBy(d => d.Month).OrderBy(g => g.Key))
{
    var list = g.ToList();
    var years = list.Select(d => d.Year).Distinct().Count();
    var precip = Deltas(list, 3);
    Console.WriteLine($"  {g.Key,3}   {Deltas(list, 0).Bias,7:F2} {Deltas(list, 1).Bias,7:F2} {Deltas(list, 2).Bias,7:F2}"
                    + $" {precip.Bias * precip.Count / years,9:F1} мм");
}

// ── Годовые ряды ────────────────────────────────────────────────────────────
var annual = pairs
    .GroupBy(d => d.Year)
    .Where(g => g.Count() >= 350)
    .Select(g => new AnnualRow
    {
        Year          = g.Key,
        Era5MeanC     = Avg(g, d => era5[d][0]),
        StationMeanC  = Avg(g, d => station[d][0]),
        Era5PrecipMm  = Sum(g, d => era5[d][3]),
        StationPrecipMm = Sum(g, d => station[d][3]),
    })
    .Select(r => r with { DeltaMeanC = Diff(r.Era5MeanC, r.StationMeanC), DeltaPrecipMm = Diff(r.Era5PrecipMm, r.StationPrecipMm) })
    .ToList();

Section("Тренды годовых средних температур");
foreach (var (name, pick) in new (string, Func<AnnualRow, double?>)[] { ("ERA5", r => r.Era5MeanC), ("станция", r => r.StationMeanC) })
{
    var pts = annual.Where(r => pick(r) is not null).Select(r => ((double)r.Year, pick(r)!.Value)).ToList();
    var (slope, _) = Ols(pts);
    Console.WriteLine($"  {name,-8} {slope * 10:F3} °C за десятилетие   (n={pts.Count} лет, {pts.Min(p => p.Item1):F0}–{pts.Max(p => p.Item1):F0})");
}

var precipYears = annual.Where(r => r.Era5PrecipMm is not null && r.StationPrecipMm is not null).ToList();
if (precipYears.Count > 0)
{
    Console.WriteLine($"  осадки за год: ERA5 {precipYears.Average(r => r.Era5PrecipMm!.Value):F0} мм, "
                    + $"станция {precipYears.Average(r => r.StationPrecipMm!.Value):F0} мм "
                    + $"({precipYears.Average(r => r.DeltaPrecipMm!.Value) / precipYears.Average(r => r.StationPrecipMm!.Value) * 100:+0;-0}%)");
}

Section("Годы с наибольшим расхождением средней температуры");
foreach (var r in annual.Where(r => r.DeltaMeanC is not null).OrderByDescending(r => Math.Abs(r.DeltaMeanC!.Value)).Take(8))
    Console.WriteLine($"  {r.Year}: ERA5 {r.Era5MeanC,5:F2}  станция {r.StationMeanC,5:F2}  Δ {r.DeltaMeanC,6:F2}");

// ── Выгрузка ────────────────────────────────────────────────────────────────
WriteCsv(AnnualFile, annual);
WriteCsv(DailyFile, pairs.Select(d => new DailyRow
{
    Date            = d,
    Era5MeanC       = era5[d][0],
    StationMeanC    = station[d][0],
    DeltaMeanC      = Diff(era5[d][0], station[d][0]),
    Era5MinC        = era5[d][1],
    StationMinC     = station[d][1],
    Era5MaxC        = era5[d][2],
    StationMaxC     = station[d][2],
    Era5PrecipMm    = era5[d][3],
    StationPrecipMm = station[d][3],
}));

Section("Готово");
Console.WriteLine($"  {AnnualFile}: {annual.Count:N0} лет");
Console.WriteLine($"  {DailyFile}: {pairs.Count:N0} суток");

// ── Расчёты ─────────────────────────────────────────────────────────────────
Stats Deltas(IEnumerable<DateOnly> dates, int index)
{
    var xs = new List<double>();
    var ys = new List<double>();
    foreach (var d in dates)
    {
        if (era5[d][index] is not { } a || station[d][index] is not { } b) continue;
        xs.Add(a); ys.Add(b);
    }
    if (xs.Count == 0) return new Stats(0, 0, 0, 0, 0);

    var diffs = xs.Zip(ys, (a, b) => a - b).ToList();
    return new Stats(
        diffs.Count,
        diffs.Average(),
        Math.Sqrt(diffs.Average(x => x * x)),
        Corr(xs, ys),
        diffs.Count(x => Math.Abs(x) > 3) * 100.0 / diffs.Count);
}

static double Corr(List<double> xs, List<double> ys)
{
    double mx = xs.Average(), my = ys.Average();
    double cov = 0, vx = 0, vy = 0;
    for (int i = 0; i < xs.Count; i++)
    {
        double dx = xs[i] - mx, dy = ys[i] - my;
        cov += dx * dy; vx += dx * dx; vy += dy * dy;
    }
    return vx == 0 || vy == 0 ? 0 : cov / Math.Sqrt(vx * vy);
}

static (double Slope, double Intercept) Ols(List<(double X, double Y)> pts)
{
    double mx = pts.Average(p => p.X), my = pts.Average(p => p.Y);
    double num = pts.Sum(p => (p.X - mx) * (p.Y - my));
    double den = pts.Sum(p => (p.X - mx) * (p.X - mx));
    double slope = den == 0 ? 0 : num / den;
    return (slope, my - slope * mx);
}

static double? Avg(IEnumerable<DateOnly> dates, Func<DateOnly, double?> pick)
{
    var v = dates.Select(pick).Where(x => x is not null).Select(x => x!.Value).ToList();
    return v.Count < 350 ? null : Math.Round(v.Average(), 2);
}

static double? Sum(IEnumerable<DateOnly> dates, Func<DateOnly, double?> pick)
{
    var v = dates.Select(pick).Where(x => x is not null).Select(x => x!.Value).ToList();
    return v.Count < 350 ? null : Math.Round(v.Sum(), 1);
}

static double? Diff(double? a, double? b) => a is null || b is null ? null : Math.Round(a.Value - b.Value, 2);

// ── Ввод-вывод ──────────────────────────────────────────────────────────────
static Dictionary<DateOnly, double?[]> Load(string path, params string[] fields)
{
    using var rdr = new StreamReader(path, new UTF8Encoding(true));
    using var csv = new CsvReader(rdr, new CsvConfiguration(CultureInfo.InvariantCulture) { MissingFieldFound = null, BadDataFound = null });
    csv.Read(); csv.ReadHeader();

    var result = new Dictionary<DateOnly, double?[]>();
    while (csv.Read())
    {
        if (!DateOnly.TryParseExact(csv.GetField("Date"), "MM/dd/yyyy", CultureInfo.InvariantCulture, DateTimeStyles.None, out var date)) continue;
        result[date] = fields.Select(f =>
            double.TryParse(csv.GetField(f), NumberStyles.Float, CultureInfo.InvariantCulture, out var x) ? x : (double?)null).ToArray();
    }
    return result;
}

static void WriteCsv<T>(string path, IEnumerable<T> rows)
{
    using var writer = new StreamWriter(path, false, new UTF8Encoding(true));
    using var csv    = new CsvWriter(writer, new CsvConfiguration(CultureInfo.InvariantCulture));
    csv.WriteRecords(rows);
}

void Section(string title)
{
    Console.WriteLine();
    Console.WriteLine($"── {title} " + new string('─', Math.Max(0, 60 - title.Length)));
}

record struct Stats(int Count, double Bias, double Rmse, double Corr, double Big);

record AnnualRow
{
    public int     Year            { get; init; }
    public double? Era5MeanC       { get; init; }
    public double? StationMeanC    { get; init; }
    public double? DeltaMeanC      { get; init; }
    public double? Era5PrecipMm    { get; init; }
    public double? StationPrecipMm { get; init; }
    public double? DeltaPrecipMm   { get; init; }
}

record DailyRow
{
    public DateOnly Date            { get; init; }
    public double?  Era5MeanC       { get; init; }
    public double?  StationMeanC    { get; init; }
    public double?  DeltaMeanC      { get; init; }
    public double?  Era5MinC        { get; init; }
    public double?  StationMinC     { get; init; }
    public double?  Era5MaxC        { get; init; }
    public double?  StationMaxC     { get; init; }
    public double?  Era5PrecipMm    { get; init; }
    public double?  StationPrecipMm { get; init; }
}
