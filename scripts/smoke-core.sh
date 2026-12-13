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

using var http = new HttpClient(new FakeApi());
var sample = await new ObservationClient(http).GetLatestAsync("06180");
return sample?.Value == 12.5 && sample.StationId == "06180" ? 0 : 1;

sealed class FakeApi : HttpMessageHandler
{
    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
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
