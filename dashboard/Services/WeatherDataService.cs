using System.Globalization;
using Microsoft.AspNetCore.Components.WebAssembly.Http;
using WeatherDashboard.Models;

namespace WeatherDashboard.Services;

/// <summary>Ход загрузки: фаза (data | parse), доля 0..1 и пояснение для экрана загрузки.</summary>
public delegate Task LoadProgress(string phase, double fraction, string? note);

public class WeatherDataService
{
    private const string DataUrl = "data/omsk_station_1916_2026.csv";

    // Если сервер не отдал Content-Length (или отдал длину сжатого тела),
    // считаем прогресс от этой оценки — она близка к размеру CSV.
    private const long EstimatedBytes = 2_700_000;
    private const long ReportEveryBytes = 96 * 1024;
    private const int ReportEveryLines = 6000;

    private readonly HttpClient _http;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private List<WeatherRecord> _records = new();

    public IReadOnlyList<WeatherRecord> Records => _records;
    public bool IsLoaded => _records.Count > 0;

    public WeatherDataService(HttpClient http)
    {
        _http = http;
    }

    public async Task LoadDataAsync(LoadProgress? onProgress = null, CancellationToken cancellationToken = default)
    {
        if (_records.Count > 0) return;

        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (_records.Count > 0) return;

            using var csv = await DownloadAsync(onProgress, cancellationToken);

            var list = new List<WeatherRecord>(40000);
            using var reader = new StreamReader(csv);
            reader.ReadLine(); // заголовок

            var totalChars = (double)csv.Length;
            long parsedChars = 0;
            var lineNo = 0;

            string? line;
            while ((line = reader.ReadLine()) is not null)
            {
                parsedChars += line.Length + 1;
                if (onProgress is not null && ++lineNo % ReportEveryLines == 0)
                {
                    await onProgress("parse", totalChars > 0 ? parsedChars / totalChars : 0,
                        $"{Thousands(lineNo)} суток");
                }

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

    // Качаем потоком, а не GetStringAsync: только так видно, сколько байт уже
    // пришло, и экран загрузки может показать честный процент.
    private async Task<MemoryStream> DownloadAsync(LoadProgress? onProgress, CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, DataUrl);
        request.SetBrowserResponseStreamingEnabled(true);

        using var response = await _http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        response.EnsureSuccessStatusCode();

        // При gzip Content-Length — длина сжатого тела, а из потока идут
        // распакованные байты, поэтому оценку подтягиваем по факту.
        var expected = response.Content.Headers.ContentLength ?? EstimatedBytes;
        var trustExpected = response.Content.Headers.ContentLength.HasValue;

        var buffer = new byte[64 * 1024];
        var body = new MemoryStream((int)Math.Clamp(expected, EstimatedBytes, 64L * 1024 * 1024));
        long read = 0, lastReported = 0;

        await using var stream = await response.Content.ReadAsStreamAsync(cancellationToken);

        int n;
        while ((n = await stream.ReadAsync(buffer, cancellationToken)) > 0)
        {
            body.Write(buffer, 0, n);
            read += n;

            if (onProgress is not null && read - lastReported >= ReportEveryBytes)
            {
                lastReported = read;
                var scale = Math.Max(expected, (long)(read * 1.02));
                var note = trustExpected && read <= expected
                    ? $"{Mb(read)} из {Mb(expected)} МБ"
                    : $"{Mb(read)} МБ";
                await onProgress("data", (double)read / scale, note);
            }
        }

        body.Position = 0;
        if (onProgress is not null) await onProgress("data", 1, $"{Mb(read)} МБ");
        return body;
    }

    private static string Thousands(int value) =>
        value.ToString("N0", CultureInfo.InvariantCulture).Replace(",", " ");

    private static string Mb(long bytes) =>
        (bytes / 1_048_576.0).ToString("0.0", CultureInfo.InvariantCulture).Replace('.', ',');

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
