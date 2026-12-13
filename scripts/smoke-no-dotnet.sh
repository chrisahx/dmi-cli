#!/usr/bin/env bash
# runtime-deps supplies OS libraries but no .NET SDK, runtime or host.
set -euo pipefail
executable=$(cd -- "$(dirname -- "${1:?executable required}")" && pwd)/$(basename -- "$1")
version=${2:?version required}
fixtures=$(mktemp -d)
trap 'rm -rf -- "$fixtures"' EXIT
python3 - "$fixtures" <<'PY'
import datetime, hashlib, json, pathlib, sys, urllib.parse
cache = pathlib.Path(sys.argv[1])
def seed(path, query, body, host='https://opendataapi.dmi.dk'):
    url = host + path + '?' + '&'.join(sorted(
        urllib.parse.quote(k, safe='') + '=' + urllib.parse.quote(v, safe='') for k, v in query.items()))
    key = hashlib.sha256((url + '|json').encode()).hexdigest().upper()
    (cache / (key + '.json')).write_text(json.dumps({'Url': url, 'RetrievedAt': datetime.datetime.now(datetime.timezone.utc).isoformat(), 'Body': json.dumps(body), 'ContentType': 'application/json'}))
seed('/v2/climateData/collections/station/items', {'limit': '1000'}, {'features': [{'geometry': {'coordinates': [12, 55]}, 'properties': {'stationId': '06188', 'name': 'Offline precipitation', 'parameterId': ['acc_precip']}}]})
seed('/v2/climateData/collections/stationValue/items', {'stationId': '06188', 'parameterId': 'acc_precip', 'timeResolution': 'day', 'datetime': '2025-01-02T23:00:00.0000000+00:00/2025-01-05T23:00:00.0000000+00:00', 'limit': '1000'}, {'features': [{'id': 'precipitation', 'properties': {'stationId': '06188', 'parameterId': 'acc_precip', 'value': 0.5, 'validity': True, 'from': '2025-01-04T00:00:00.001+01:00', 'to': '2025-01-05T00:00:00+01:00'}}]})
# Seed today's key independently of the executable; no provider/network required.
from zoneinfo import ZoneInfo
today = datetime.datetime.now(ZoneInfo('Europe/Copenhagen')).date()
offset = int(datetime.datetime.now(ZoneInfo('Europe/Copenhagen')).utcoffset().total_seconds())
instant = int(datetime.datetime.combine(today, datetime.time(), datetime.timezone(datetime.timedelta(seconds=offset))).timestamp())
seed('/v1/forecast', {'latitude': '55', 'longitude': '12', 'temperature_unit': 'celsius',
    'wind_speed_unit': 'ms', 'precipitation_unit': 'mm', 'timezone': 'Europe/Copenhagen',
    'timeformat': 'unixtime', 'start_date': today.isoformat(), 'end_date': today.isoformat(),
    'daily': 'weather_code,temperature_2m_min,temperature_2m_max,apparent_temperature_min,apparent_temperature_max'},
    {'latitude': 55, 'longitude': 12, 'timezone': 'Europe/Copenhagen', 'utc_offset_seconds': offset,
     'daily_units': {'time': 'unixtime', 'weather_code': 'wmo code', **dict.fromkeys(['temperature_2m_min','temperature_2m_max','apparent_temperature_min','apparent_temperature_max'], '°C')},
     'daily': {'time': [instant], 'weather_code': [3], 'temperature_2m_min': [1.25], 'temperature_2m_max': [5.25], 'apparent_temperature_min': [0.5], 'apparent_temperature_max': [4.5]}},
    host='https://api.open-meteo.com')
PY
docker run --rm --network none \
  --mount "type=bind,src=$executable,dst=/bundle/dmi,readonly" \
  --mount "type=bind,src=$fixtures,dst=/fixtures,readonly" \
  --env EXPECTED_VERSION="$version" \
  --entrypoint /bin/bash mcr.microsoft.com/dotnet/runtime-deps:10.0-noble -euc '
    ! command -v dotnet
    export HOME=/tmp/dmi-user DMI_CONFIG_DIR=/tmp/dmi-user/config DMI_CACHE_DIR=/tmp/dmi-user/cache
    mkdir -p "$HOME"
    cd "$HOME"
    test "$(/bundle/dmi --version)" = "$EXPECTED_VERSION"
    /bundle/dmi --help | grep -q history
    /bundle/dmi location set home --lat 55 --lon 12 --json > set.json
    /bundle/dmi location list --json > locations.json
    grep -q home locations.json
    code=0
    /bundle/dmi history --station 06180 --date 2999-01-01 --json > error.json || code=$?
    test "$code" = 2
    grep -q invalid_arguments error.json
    mkdir -p "$DMI_CACHE_DIR"
    cp /fixtures/*.json "$DMI_CACHE_DIR/"
    /bundle/dmi history --station 06188 --date 2025-01-04 --metrics precipitation --require-complete --json > precipitation.json
    /bundle/dmi forecast --location home --metrics temperature --require-complete --json > forecast.json
    grep -q Open-Meteo forecast.json
    grep -q temperature_max_c forecast.json
    grep -q precipitation_mm precipitation.json
    grep -q '\''"value": 0.5'\'' precipitation.json
  '
