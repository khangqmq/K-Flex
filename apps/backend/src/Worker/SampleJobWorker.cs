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
                await using var command = postgres.CreateCommand("""
                    WITH next_job AS (
                        SELECT id
                        FROM platform.jobs
                        WHERE kind = 'system.noop' AND state = 'queued'
                          AND available_at <= CURRENT_TIMESTAMP AND attempts < max_attempts
                        ORDER BY available_at, id
                        LIMIT 1
                        FOR UPDATE SKIP LOCKED
                    )
                    UPDATE platform.jobs AS job
                    SET state = 'succeeded', attempts = attempts + 1, finished_at = CURRENT_TIMESTAMP
                    FROM next_job
                    WHERE job.id = next_job.id
                    RETURNING job.id
                    """);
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
