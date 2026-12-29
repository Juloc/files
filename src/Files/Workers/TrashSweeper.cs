using Files.Computers;
using Files.Explorer;
using Files.Trash;
using Microsoft.Extensions.Hosting;
using Files.Pick;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Files.Trash;

/// <summary>Empties the recycle bin of what is older than 30 days, removes the leftover temporary files of an upload (older than a day) in the own places and the tickets and slots of other apps that ran out (decision 74) and the old requests of computers (decision 147): at start and then once a day (the time comes from <see cref="TimeProvider"/>).</summary>
public sealed class TrashSweeper(TrashBin bin, LocalRoots roots, NpgsqlDataSource db, TimeProvider clock, ILogger<TrashSweeper> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromDays(1), clock);
        do
        {
            try { await bin.SweepAsync(clock.GetUtcNow(), stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError("The sweep of the recycle bin failed ({Type})", e.GetType().Name); }
            try { roots.SweepTemp(clock.GetUtcNow(), stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError("The sweep of the temporary files failed ({Type})", e.GetType().Name); }
            try { await PickStore.SweepAsync(db, clock.GetUtcNow(), stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError("The sweep of the tickets and slots failed ({Type})", e.GetType().Name); }
            try { await ComputerRequestStore.SweepAsync(db, clock.GetUtcNow(), stoppingToken); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogError("The sweep of the requests of computers failed ({Type})", e.GetType().Name); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken));
    }
}
