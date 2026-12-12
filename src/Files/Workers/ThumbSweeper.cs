using Microsoft.Extensions.Hosting;

namespace Files.Thumbs;

/// <summary>Sweeps the thumbnail cache (old thumbnails, leftovers of the temporary folder) at start and then once a day, so a quiet app does not keep them until the next 200th render.</summary>
public sealed class ThumbSweeper(ThumbCache cache) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1));
        do { await Task.Run(cache.Sweep, stoppingToken); }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
