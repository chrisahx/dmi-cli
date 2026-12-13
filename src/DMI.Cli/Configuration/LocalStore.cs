using System.Text.Json;
using DMI.Core.Models;

namespace DMI.Cli.Configuration;

public sealed record SavedLocation(
    string Name,
    Coordinate Coordinate,
    string? ClimateStation = null,
    string? ObservationStation = null
);

public sealed class LocalConfiguration
{
    public int Version { get; set; } = 1;
    public string? DefaultLocation { get; set; }
    public Dictionary<string, SavedLocation> Locations { get; set; } = new(StringComparer.Ordinal);
}

public sealed class LocalStore(string directory)
{
    public static string ConfigDirectory =>
        Environment.GetEnvironmentVariable("DMI_CONFIG_DIR")
        ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData),
            "dmi"
        );
    public static string CacheDirectory =>
        Environment.GetEnvironmentVariable("DMI_CACHE_DIR")
        ?? (
            OperatingSystem.IsWindows()
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                    "dmi",
                    "cache"
                )
            : OperatingSystem.IsMacOS()
                ? Path.Combine(
                    Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                    "Library",
                    "Caches",
                    "dmi"
                )
            : Path.Combine(
                Environment.GetEnvironmentVariable("XDG_CACHE_HOME")
                    ?? Path.Combine(
                        Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                        ".cache"
                    ),
                "dmi"
            )
        );

    public LocalConfiguration Read()
    {
        var path = Path.Combine(directory, "config.json");
        if (!File.Exists(path))
            return new();
        try
        {
            var value = JsonSerializer.Deserialize<LocalConfiguration>(File.ReadAllText(path))
                ?? throw new JsonException();
            if (
                value.Version != 1
                || value.Locations == null
                || value.Locations.Any(pair =>
                    pair.Value is null
                    || pair.Value.Coordinate is null
                    || string.IsNullOrWhiteSpace(pair.Key)
                    || pair.Value.Name != pair.Key
                )
                || value.DefaultLocation is not null
                    && !value.Locations.ContainsKey(value.DefaultLocation)
            )
                throw new JsonException();
            return value;
        }
        catch (Exception ex) when (ex is JsonException or ArgumentException)
        {
            throw new IOException(
                "Invalid DMI config; repair or move config.json before continuing.",
                ex
            );
        }
    }

    public async Task<LocalConfiguration> UpdateAsync(
        Action<LocalConfiguration> update,
        CancellationToken ct
    )
    {
        Directory.CreateDirectory(directory);
        await using var mutex = await LockAsync(Path.Combine(directory, "config.lock"), ct);
        var config = Read();
        update(config);
        await AtomicWriteAsync(
            Path.Combine(directory, "config.json"),
            JsonSerializer.Serialize(config, new JsonSerializerOptions { WriteIndented = true }),
            ct
        );
        return config;
    }

    private static async Task<FileStream> LockAsync(string path, CancellationToken ct)
    {
        for (var attempt = 0; ; attempt++)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None
                );
            }
            catch (IOException) when (attempt < 100)
            {
                await Task.Delay(25, ct);
            }
        }
    }

    public static async Task AtomicWriteAsync(string path, string content, CancellationToken ct)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        var temporary = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        try
        {
            await File.WriteAllTextAsync(temporary, content, ct);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
                File.Delete(temporary);
        }
    }
}
