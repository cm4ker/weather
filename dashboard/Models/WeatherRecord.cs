namespace WeatherDashboard.Models;

public record WeatherRecord
{
    public DateOnly Date { get; init; }
    public int Year { get; init; }
    public int Month { get; init; }
    public int Day { get; init; }
    public double? TempMaxC { get; init; }
    public double? TempMinC { get; init; }
    public double? TempMeanC { get; init; }
    public double? FeelsMaxC { get; init; }
    public double? FeelsMinC { get; init; }
    public double? PrecipMm { get; init; }
    public double? RainMm { get; init; }
    public double? SnowfallCm { get; init; }
    public double? WindMaxMs { get; init; }
    public double? WindGustsMs { get; init; }
    public double? WindDirDeg { get; init; }
    public double? SolarMJm2 { get; init; }
    public double? EvapotranspMm { get; init; }
    public int? WmoCode { get; init; }
    public string WmoDesc { get; init; } = "";
    
    public string Season => Month switch
    {
        12 or 1 or 2 => "Зима",
        3 or 4 or 5 => "Весна",
        6 or 7 or 8 => "Лето",
        _ => "Осень"
    };
    
    public string MonthName => Month switch
    {
        1 => "Январь", 2 => "Февраль", 3 => "Март", 4 => "Апрель",
        5 => "Май", 6 => "Июнь", 7 => "Июль", 8 => "Август",
        9 => "Сентябрь", 10 => "Октябрь", 11 => "Ноябрь", _ => "Декабрь"
    };
    
    public int Decade => (Year / 10) * 10;
}