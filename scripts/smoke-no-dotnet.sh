#!/usr/bin/env bash
# runtime-deps supplies OS libraries but no .NET SDK, runtime or host.
set -euo pipefail
executable=$(cd -- "$(dirname -- "${1:?executable required}")" && pwd)/$(basename -- "$1")
version=${2:?version required}
docker run --rm --network none \
  --mount "type=bind,src=$executable,dst=/bundle/dmi,readonly" \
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
  '
