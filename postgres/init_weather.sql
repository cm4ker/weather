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