using System.Globalization;
using WeatherDashboard.Models;

namespace WeatherDashboard.Services;

public class WeatherDataService
{
    private const string DataUrl = "data/omsk_station_1916_2026.csv";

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

                // Date,Year,Month,Day,TempMeanC,TempMinC,TempMaxC,PrecipMm,
                // SnowDepthCm,PressureHpa,WindMaxMs,SrcMean,SrcMin,SrcMax,SrcPrecip
                var p = line.Split(',');
                if (p.Length < 15) continue;

                var year = int.Parse(p[1], CultureInfo.InvariantCulture);
                var month = int.Parse(p[2], CultureInfo.InvariantCulture);
                var day = int.Parse(p[3], CultureInfo.InvariantCulture);

                list.Add(new WeatherRecord
                {
                    Date = new DateOnly(year, month, day),
                    Year = year,
                    Month = month,
                    Day = day,
                    TempMeanC = ParseDouble(p[4]),
                    TempMinC = ParseDouble(p[5]),
                    TempMaxC = ParseDouble(p[6]),
                    PrecipMm = ParseDouble(p[7]),
                    SnowDepthCm = ParseDouble(p[8]),
                    PressureHpa = ParseDouble(p[9]),
                    WindMaxMs = ParseDouble(p[10]),
                    SrcMean = p[11]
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
}
