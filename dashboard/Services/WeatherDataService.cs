using System.Globalization;
using WeatherDashboard.Models;

namespace WeatherDashboard.Services;

public class WeatherDataService
{
    private const string DataUrl = "data/omsk_weather_1940_2025.csv";

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<WeatherRecord> _records = new();

    public IReadOnlyList<WeatherRecord> Records => _records;
    public bool IsLoaded => _records.Count > 0;

    public WeatherDataService(HttpClient http)
    {
        _http = http;
    }

    public async Task LoadDataAsync(CancellationToken cancellationToken = default)
    {
        if (_records.Count > 0) return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_records.Count > 0) return;

            var csv = await _http.GetStringAsync(DataUrl, cancellationToken);

            var list = new List<WeatherRecord>(40000);
            using var reader = new StringReader(csv);
            reader.ReadLine(); // заголовок

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                if (line.Length == 0) continue;

                var p = line.Split(',');
                if (p.Length < 19) continue;

                var year = int.Parse(p[1], CultureInfo.InvariantCulture);
                var month = int.Parse(p[2], CultureInfo.InvariantCulture);
                var day = int.Parse(p[3], CultureInfo.InvariantCulture);

                list.Add(new WeatherRecord
                {
                    Date = new DateOnly(year, month, day),
                    Year = year,
                    Month = month,
                    Day = day,
                    TempMaxC = ParseDouble(p[4]),
                    TempMinC = ParseDouble(p[5]),
                    TempMeanC = ParseDouble(p[6]),
                    FeelsMaxC = ParseDouble(p[7]),
                    FeelsMinC = ParseDouble(p[8]),
                    PrecipMm = ParseDouble(p[9]),
                    RainMm = ParseDouble(p[10]),
                    SnowfallCm = ParseDouble(p[11]),
                    WindMaxMs = ParseDouble(p[12]),
                    WindGustsMs = ParseDouble(p[13]),
                    WindDirDeg = ParseDouble(p[14]),
                    SolarMJm2 = ParseDouble(p[15]),
                    EvapotranspMm = ParseDouble(p[16]),
                    WmoCode = ParseInt(p[17]),
                    WmoDesc = p.Length > 19 ? string.Join(",", p[18..]) : p[18]
                });
            }

            _records = list;
        }
        finally
        {
            _gate.Release();
        }
    }

    public IEnumerable<WeatherRecord> Filter(DateOnly? from, DateOnly? to, IEnumerable<string>? seasons)
    {
        var query = _records.AsEnumerable();
        if (from.HasValue) query = query.Where(r => r.Date >= from.Value);
        if (to.HasValue) query = query.Where(r => r.Date <= to.Value);
        if (seasons?.Any() == true) query = query.Where(r => seasons.Contains(r.Season));
        return query;
    }

    public IEnumerable<(int Year, double AvgTemp)> GetYearlyAvgTemp(IEnumerable<WeatherRecord> data) =>
        data.Where(r => r.TempMeanC.HasValue)
            .GroupBy(r => r.Year)
            .Select(g => (g.Key, g.Average(r => r.TempMeanC!.Value)))
            .OrderBy(x => x.Key);

    public IEnumerable<(int Decade, double AvgTemp)> GetDecadeAvgTemp(IEnumerable<WeatherRecord> data) =>
        data.Where(r => r.TempMeanC.HasValue)
            .GroupBy(r => r.Decade)
            .Select(g => (g.Key, g.Average(r => r.TempMeanC!.Value)))
            .OrderBy(x => x.Key);

    public IEnumerable<(int Month, double AvgMax, double Avg, double AvgMin)> GetMonthlyClimate(IEnumerable<WeatherRecord> data) =>
        data.GroupBy(r => r.Month)
            .Select(g => (
                g.Key,
                g.Where(r => r.TempMaxC.HasValue).Average(r => r.TempMaxC!.Value),
                g.Where(r => r.TempMeanC.HasValue).Average(r => r.TempMeanC!.Value),
                g.Where(r => r.TempMinC.HasValue).Average(r => r.TempMinC!.Value)
            ))
            .OrderBy(x => x.Key);

    public (double Slope, double Intercept) CalculateTrend(IEnumerable<(int Year, double Value)> data)
    {
        var list = data.ToList();
        var n = list.Count;
        if (n < 2) return (0, 0);

        var sumX = list.Sum(p => (double)p.Year);
        var sumY = list.Sum(p => p.Value);
        var sumXY = list.Sum(p => p.Year * p.Value);
        var sumX2 = list.Sum(p => (double)p.Year * p.Year);

        var slope = (n * sumXY - sumX * sumY) / (n * sumX2 - sumX * sumX);
        var intercept = (sumY - slope * sumX) / n;

        return (slope, intercept);
    }

    private static double? ParseDouble(string value) =>
        value.Length == 0 ? null : double.Parse(value, CultureInfo.InvariantCulture);

    private static int? ParseInt(string value) =>
        value.Length == 0 ? null : int.Parse(value, CultureInfo.InvariantCulture);
}
