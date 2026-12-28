using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netflix.Modules.Activity;
using Npgsql;
using StackExchange.Redis;

namespace Netflix.Worker;

internal sealed class ProgressFlushWorker(ProgressBuffer buffer, ActivityStore store,
    ILogger<ProgressFlushWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var batch = await buffer.ReadBatch();
                if (batch.Length > 0)
                {
                    await store.FlushProgress(batch.Select(row => row.Update).ToArray(), stoppingToken);
                    await buffer.Acknowledge(batch);
                }
                if (batch.Length == ProgressBuffer.BatchSize)
                    continue;
            }
            catch (Exception error) when (error is RedisException or NpgsqlException)
            {
                logger.LogWarning("Progress flush failed ({ErrorType}); pending updates remain queued", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), stoppingToken);
        }
    }
}
