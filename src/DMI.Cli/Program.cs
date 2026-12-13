using DMI.Cli;
using DMI.Cli.Caching;
using DMI.Cli.Configuration;

using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += (_, e) =>
{
    e.Cancel = true;
    cancellation.Cancel();
};
using var cache = new ResponseCache(LocalStore.CacheDirectory, new HttpClientHandler());
using var http = new HttpClient(cache);
return await CliApplication.RunAsync(
    args,
    http,
    LocalStore.ConfigDirectory,
    LocalStore.CacheDirectory,
    Console.Out,
    Console.Error,
    cancellationToken: cancellation.Token,
    cache: cache
);
