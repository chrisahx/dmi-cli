using System.Net;
using System.Text.Json.Nodes;
using DMI.Core;
using DMI.Core.Models;

namespace DMI.Tests.Core;

public class ForecastTests
{
    [Fact]
    public async Task MetadataDrivenKelvinConversionAndRunPinning()
    {
        var run = "2026-12-13T030000Z";
        using var handler = new FakeHttp(
            (r, _) =>
            {
                var path = r.RequestUri!.AbsolutePath;
                return FakeHttp.Json(
                    path.EndsWith("/instances") ? FakeHttp.Fixture("forecast-instances")
                    : path.EndsWith("/position")
                        ? """{"features":[{"geometry":{"coordinates":[12.56,55.68]},"properties":{"step":"2026-12-14T01:00:00Z","temperature-2m":273.15,"temperature-2m-minimum":272.15,"temperature-2m-maximum":274.15}}]}"""
                    : FakeHttp.Fixture("forecast-collection")
                );
            }
        );
        using var http = new HttpClient(handler);
        var result = await new ForecastClient(http).GetTemperatureAsync(
            new(55.6761, 12.5683),
            new(2026, 12, 14)
        );
        Assert.Equal(run, result.Run.Id);
        Assert.Equal(0, result.Samples[0].Temperature);
        Assert.Equal(-1, result.Day.Minimum);
        Assert.False(result.Day.Complete);
        Assert.All(handler.Uris.Where(u => !u.AbsolutePath.EndsWith("/instances")), u =>
            Assert.Contains(run, u.AbsolutePath)
        );
        Assert.Equal(new Coordinate(55.68, 12.56), result.GridCoordinate);
    }

    [Fact]
    public async Task ExpiredRunRestartsDiscoveryOnce()
    {
        using var handler = new FakeHttp(
            (r, _) =>
                r.RequestUri!.AbsolutePath.EndsWith("/instances")
                    ? FakeHttp.Json(FakeHttp.Fixture("forecast-instances"))
                    : FakeHttp.Json("{}", HttpStatusCode.Gone)
        );
        using var http = new HttpClient(handler);
        await Assert.ThrowsAsync<DmiApiException>(() =>
            new ForecastClient(http).GetTemperatureAsync(new(55, 12), new(2026, 12, 14))
        );
        Assert.Equal(4, handler.Calls);
    }

    [Fact]
    public async Task RealHourlyExtremesFixtureUsesStepAndPoint()
    {
        using var handler = new FakeHttp(
            (_, _) => FakeHttp.Json(FakeHttp.Fixture("forecast-extremes"))
        );
        using var http = new HttpClient(handler);
        var point = await new ForecastClient(http).GetPointAsync(
            "run",
            new(55, 12),
            DateTimeOffset.UtcNow,
            DateTimeOffset.UtcNow,
            ["temperature-2m-minimum"]
        );
        Assert.Equal(3, point.GetProperty("features").GetArrayLength());
    }
}
