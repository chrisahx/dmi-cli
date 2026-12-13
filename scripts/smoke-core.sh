#!/usr/bin/env bash
# Independent local-feed SDK consumer, with an isolated package directory.
set -euo pipefail
root=$(cd -- "$(dirname -- "${BASH_SOURCE[0]}")/.." && pwd)
temp=$(mktemp -d)
trap 'rm -rf -- "$temp"' EXIT
version=${1:-0.1.0-smoke}
packages=${2:-"$temp/packages"}
mkdir -p "$packages"
packages=$(cd -- "$packages" && pwd)
if [[ ! -f "$packages/DMI.Core.$version.nupkg" ]]; then
  dotnet pack "$root/src/DMI.Core/DMI.Core.csproj" -c Release -o "$packages" -p:Version="$version"
fi
mkdir "$temp/source"
cp "$packages/DMI.Core.$version.nupkg" "$temp/source/"
export NUGET_PACKAGES="$temp/cache"
dotnet new console -f net10.0 -o "$temp/consumer" --no-restore
dotnet add "$temp/consumer/consumer.csproj" package DMI.Core --version "$version" --no-restore
cat > "$temp/consumer/Program.cs" <<'CS'
using System.Net;
using DMI.Core;
using DMI.Core.Models;
using DMI.Core.Weather;

using var http = new HttpClient(new FakeApi());
var sample = await new ObservationClient(http).GetLatestAsync("06180");
var climate = new ClimateClient(http);
var temperature = await new TemperatureService(climate).GetHistoryAsync(new(2025, 1, 4), new(2025, 1, 4), stationId: "06180");
var weather = await new HistoricalWeatherService(climate).GetHistoryAsync(new(2025, 1, 4), new(2025, 1, 4),
    WeatherMetrics.Precipitation | WeatherMetrics.Sunshine, stationId: "06180");
var today = new DateOnly(2026, 12, 13);
var outlook = await new OpenMeteoForecastClient(http).GetForecastAsync(
    new(new Coordinate(55, 12), today, today, WeatherMetrics.Temperature));
return outlook.Complete && outlook.Provider == "Open-Meteo" && outlook.Periods[0].Fields["temperature_max_c"].Value == 5.25
    && sample?.Value == 12.5 && sample.StationId == "06180" && temperature.Days[0].Minimum == 12.5
    && weather.Complete && weather.Days[0].Fields["precipitation_mm"].Value == 12.5 ? 0 : 1;

sealed class FakeApi : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        if (request.RequestUri?.Host == "api.open-meteo.com")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                {"latitude":55,"longitude":12,"timezone":"Europe/Copenhagen","utc_offset_seconds":3600,
                 "daily_units":{"time":"unixtime","weather_code":"wmo code","temperature_2m_min":"°C","temperature_2m_max":"°C","apparent_temperature_min":"°C","apparent_temperature_max":"°C"},
                 "daily":{"time":[1797116400],"weather_code":[3],"temperature_2m_min":[1.25],"temperature_2m_max":[5.25],"apparent_temperature_min":[0.5],"apparent_temperature_max":[4.5]}}
                """) });
        if (request.RequestUri?.AbsolutePath == "/v2/climateData/collections/station/items")
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent("""
                {"features":[{"geometry":{"coordinates":[12,55]},"properties":{"stationId":"06180","name":"Fixture","parameterId":["min_temp","max_temp_w_date","mean_temp","acc_precip","bright_sunshine"]}}]}
                """) });
        if (request.RequestUri?.AbsolutePath == "/v2/climateData/collections/stationValue/items")
        {
            var parameter = Uri.UnescapeDataString(request.RequestUri.Query).Split('&').Single(x => x.StartsWith("parameterId=")).Split('=')[1];
            return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent($$$"""
                {"features":[{"id":"fixture","properties":{"stationId":"06180","parameterId":"{{{parameter}}}","value":12.5,"validity":true,"from":"2025-01-04T00:00:00.001+01:00","to":"2025-01-05T00:00:00+01:00"}}]}
                """) });
        }
        if (request.RequestUri?.AbsolutePath != "/v2/metObs/collections/observation/items")
            throw new InvalidOperationException("Unexpected request.");
        return Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent("""
                {"features":[{"id":"fixture","properties":{"stationId":"06180","parameterId":"temp_dry","value":12.5,"observed":"2025-01-04T12:00:00Z"}}]}
                """)
        });
    }
}
CS
dotnet restore "$temp/consumer/consumer.csproj" --source "$temp/source"
dotnet run --project "$temp/consumer/consumer.csproj" --no-restore
