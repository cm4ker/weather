# Omsk Weather

Дашборд погоды Омска (1940 — н.в.) на Blazor WebAssembly. Данные — [Open-Meteo](https://open-meteo.com/) (архивный API).

## Структура

- `dashboard/` — standalone Blazor WASM дашборд (MudBlazor + Plotly.Blazor). Датасет лежит в `dashboard/wwwroot/data/`.
- `scipts.cs` — file-based C# скрипт обновления датасета (`dotnet run scipts.cs`). Пишет `omsk_weather_1940_2025.csv` в корень; перед запуском обрезать CSV до границы 7-дневки от 1940-01-01, затем скопировать результат в `dashboard/wwwroot/data/`.
- `weather-import/` — импорт CSV в PostgreSQL.
- `postgres/` — схема БД (см. `POSTGRES_SETUP.md`).

## Локальный запуск

```bash
dotnet run --project dashboard
```

## Деплой

Пуш в `main` собирает `dashboard` и выкладывает `publish/wwwroot` по FTP (GitHub Actions, `.github/workflows/deploy.yml`).

Секреты репозитория (Settings → Secrets and variables → Actions):

| Секрет | Назначение |
|---|---|
| `FTP_SERVER` | адрес FTP-сервера |
| `FTP_USERNAME` | логин |
| `FTP_PASSWORD` | пароль |
| `FTP_SERVER_DIR` | целевая папка на сервере (опционально, по умолчанию `./`) |
