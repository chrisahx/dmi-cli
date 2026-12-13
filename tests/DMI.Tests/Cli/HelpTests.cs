using System.Text.Json;
using DMI.Cli;

namespace DMI.Tests.Cli;

public class HelpTests
{
    [Theory]
    [InlineData("", "No API key is required.")]
    [InlineData("history", "Choose exactly one date selector")]
    [InlineData("stations", "Advertised station capabilities")]
    [InlineData("now", "not a forecast")]
    [InlineData("observations", "Sampling completeness is unknown")]
    [InlineData("forecast", "commercial endpoint/key support is not implemented")]
    [InlineData("location", "Save named coordinates")]
    [InlineData("location set", "Replaces the entire saved entry")]
    [InlineData("location list", "Reads local configuration")]
    [InlineData("location remove", "Removing the default leaves no default selected")]
    [InlineData("location default", "Requires an existing NAME")]
    [InlineData("cache", "Manage locally cached API responses")]
    [InlineData("cache clear", "Saved locations and exported files are unchanged")]
    public async Task EveryHelpPageHasContextAndExamplesWithoutSideEffects(
        string command,
        string expected
    )
    {
        using var directory = new TemporaryDirectory();
        using var handler = new FakeHttp((_, _) => throw new Exception("Unexpected network"));
        using var http = new HttpClient(handler);
        foreach (var json in new[] { false, true })
        {
            using var stdout = new StringWriter();
            using var stderr = new StringWriter();
            var args = command
                .Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Concat(json ? ["--help", "--json"] : new[] { "--help" })
                .ToArray();
            var code = await CliApplication.RunAsync(
                args,
                http,
                Path.Combine(directory.Path, "config"),
                Path.Combine(directory.Path, "cache"),
                stdout,
                stderr
            );
            Assert.Equal(0, code);
            Assert.Equal("", stderr.ToString());
            var text = stdout.ToString();
            if (json)
            {
                using var document = JsonDocument.Parse(text);
                text = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
                Assert.DoesNotContain("\u001b", text, StringComparison.Ordinal);
            }
            // Spectre wraps descriptions based on terminal width.
            text = string.Join(
                ' ',
                text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)
            );
            Assert.Contains(expected, text);
            Assert.Contains("EXAMPLES", text);
        }
        Assert.Equal(0, handler.Calls);
        Assert.Empty(Directory.EnumerateFileSystemEntries(directory.Path));
    }

    [Theory]
    [InlineData("history", "Inclusive start date", "Rolling year through yesterday")]
    [InlineData("stations", "Station catalog", "Station capability/validity date")]
    [InlineData("now", "Positive observation-age threshold", "preserving leading zeros")]
    [InlineData("observations", "exact trailing 24-hour window", "midnight to now")]
    [InlineData("forecast", "1–7 local dates including today", "mutually exclusive with --daily")]
    [InlineData(
        "location set",
        "Latitude in decimal degrees",
        "Optional climate station preference"
    )]
    public async Task OptionsExplainInputsAndConstraints(
        string command,
        string first,
        string second
    )
    {
        using var directory = new TemporaryDirectory();
        using var http = new HttpClient(
            new FakeHttp((_, _) => throw new Exception("Unexpected network"))
        );
        using var stdout = new StringWriter();
        var code = await CliApplication.RunAsync(
            [.. command.Split(' '), "--help", "--json"],
            http,
            directory.Path,
            directory.Path,
            stdout,
            TextWriter.Null
        );
        Assert.Equal(0, code);
        using var document = JsonDocument.Parse(stdout.ToString());
        var text = document.RootElement.GetProperty("data").GetProperty("text").GetString()!;
        text = string.Join(' ', text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        Assert.Contains(first, text);
        Assert.Contains(second, text);
    }
}
