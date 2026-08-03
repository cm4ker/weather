# Weather Dashboard to Postgres

## What changed

- `dashboard` no longer reads `wwwroot/data/omsk_weather_1940_2025.csv` directly.
- `dashboard-api` serves weather records from PostgreSQL.
- `weather-import` creates `weather.daily_weather` and imports the CSV file.

## Default endpoints

- Client: `http://localhost:5248`
- API: `http://localhost:5080`
- Database host: `server.lan`

## Configure database access

Update the connection string in `dashboard-api/appsettings.json` or pass it via environment variable:

```powershell
$env:ConnectionStrings__WeatherDb = "Host=server.lan;Port=5432;Database=weather;Username=postgres;Password=postgres;Include Error Detail=true"
```

The importer also accepts:

```powershell
$env:WEATHER_DB = "Host=server.lan;Port=5432;Database=weather;Username=postgres;Password=postgres;Include Error Detail=true"
```

## Import CSV into Postgres

```powershell
dotnet run --project .\weather-import\WeatherImport.csproj
```

Optional CSV path:

```powershell
dotnet run --project .\weather-import\WeatherImport.csproj -- .\omsk_weather_1940_2025.csv
```

## Run API

```powershell
dotnet run --project .\dashboard-api\WeatherDashboard.Api.csproj
```

Health check:

```powershell
Invoke-RestMethod http://localhost:5080/api/weather/health
```

## Run client

The client reads `dashboard/wwwroot/appsettings.json`. If API URL changes, update `ApiBaseUrl` there.

```powershell
dotnet run --project .\dashboard\WeatherDashboard.csproj
```