using System.Net;
using System.Text.Json;

namespace DMI.Tests;

internal sealed class FakeHttp(Func<HttpRequestMessage, int, HttpResponseMessage> respond)
    : HttpMessageHandler
{
    internal int Calls { get; private set; }
    internal List<Uri> Uris { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken ct
    )
    {
        ct.ThrowIfCancellationRequested();
        Uris.Add(request.RequestUri!);
        return Task.FromResult(respond(request, ++Calls));
    }

    internal static HttpResponseMessage Json(
        string content,
        HttpStatusCode status = HttpStatusCode.OK
    ) => new(status) { Content = new StringContent(content) };

    internal static string Fixture(string name) =>
        File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "Fixtures", name + ".json"));

    internal static JsonElement Element(string content = "{}") =>
        JsonSerializer.Deserialize<JsonElement>(content);
}

internal sealed class FixedClock(DateTimeOffset now) : TimeProvider
{
    public override DateTimeOffset GetUtcNow() => now;
}

internal sealed class TemporaryDirectory : IDisposable
{
    internal string Path { get; } =
        System.IO.Path.Combine(
            System.IO.Path.GetTempPath(),
            "dmi-tests-" + Guid.NewGuid().ToString("N")
        );

    public TemporaryDirectory() => Directory.CreateDirectory(Path);

    public void Dispose() => Directory.Delete(Path, true);
}
