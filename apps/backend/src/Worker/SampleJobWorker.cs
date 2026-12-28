using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Npgsql;

namespace Netflix.Worker;

internal sealed class SampleJobWorker(NpgsqlDataSource postgres, ILogger<SampleJobWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                // shortcut: atomic no-op jobs only, add leased handlers before running jobs with side effects.
                await using var command = postgres.CreateCommand("SELECT platform.api_complete_sample_job()");
                if (await command.ExecuteScalarAsync(stoppingToken) is Guid id)
                {
                    logger.LogInformation("Completed sample job {JobId}", id);
                }
            }
            catch (NpgsqlException exception)
            {
                logger.LogWarning("Could not poll the job queue ({ErrorType})", exception.GetType().Name);
            }
        }
    }
}
