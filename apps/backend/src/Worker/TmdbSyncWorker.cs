using System.Text.Json;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netflix.Modules.Catalog;
using Npgsql;
using NpgsqlTypes;

namespace Netflix.Worker;

internal sealed class TmdbSyncWorker(NpgsqlDataSource database, TmdbClient tmdb, CatalogWriter catalog,
    ILogger<TmdbSyncWorker> logger) : BackgroundService
{
    private const int FailureThreshold = 3;
    private static readonly TimeSpan SuccessInterval = TimeSpan.FromHours(12);
    private static readonly TimeSpan CircuitInterval = TimeSpan.FromMinutes(15);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(30));
        do
        {
            try
            {
                await RunOnceAsync(stoppingToken);
            }
            catch (NpgsqlException error)
            {
                logger.LogWarning("Could not update the TMDB job ({ErrorType})", error.GetType().Name);
            }
        } while (await timer.WaitForNextTickAsync(stoppingToken));
    }

    internal async Task<bool> RunOnceAsync(CancellationToken stoppingToken)
    {
        var lease = Guid.NewGuid();
        if (await ClaimAsync(lease, stoppingToken) is not { } failures)
            return true;

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        deadline.CancelAfter(TimeSpan.FromMinutes(8));
        IReadOnlyList<TmdbMovie> movies;
        try
        {
            movies = await tmdb.PopularAsync(failures >= FailureThreshold, deadline.Token);
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
            error is TmdbRateLimitException or HttpRequestException or OperationCanceledException or
                JsonException or InvalidDataException)
        {
            var code = error switch
            {
                TmdbRateLimitException => "rate_limit",
                HttpRequestException { StatusCode: { } status } => $"http_{(int)status}",
                OperationCanceledException => "timeout",
                HttpRequestException => "transport",
                _ => "invalid_data"
            };
            logger.LogWarning("TMDB sync failed ({ErrorCode}); keeping the previous catalog", code);
            failures = Math.Min(failures + 1, FailureThreshold);
            var delay = failures >= FailureThreshold
                ? CircuitInterval : TimeSpan.FromSeconds(15 << (failures - 1));
            if (error is TmdbRateLimitException limit && limit.RetryAfter > delay)
                delay = limit.RetryAfter;
            delay += TimeSpan.FromMilliseconds(Random.Shared.Next(1, 1001));
            if (await FinishAsync(lease, delay, code, failures, null, stoppingToken) && failures >= FailureThreshold)
                logger.LogWarning("TMDB circuit open for {PauseSeconds} seconds", delay.TotalSeconds);
            return false;
        }

        try
        {
            if (!await FinishAsync(lease, SuccessInterval, null, 0, movies, deadline.Token))
                return false;
            logger.LogInformation("Refreshed the TMDB popular list from {MovieCount} movie details", movies.Count);
            return true;
        }
        catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
            error is NpgsqlException or OperationCanceledException)
        {
            logger.LogWarning("TMDB catalog could not be saved ({ErrorType}); keeping the previous catalog", error.GetType().Name);
            await FinishAsync(lease, TimeSpan.FromSeconds(30), "database", null, null, stoppingToken);
            return false;
        }
    }

    private async Task<int?> ClaimAsync(Guid lease, CancellationToken cancellation)
    {
        await using var claim = database.CreateCommand("SELECT platform.api_claim_tmdb_sync($1)");
        claim.Parameters.AddWithValue(lease);
        return await claim.ExecuteScalarAsync(cancellation) is int failures ? failures : null;
    }

    private async Task<bool> FinishAsync(Guid lease, TimeSpan delay, string? error, int? failures,
        IReadOnlyList<TmdbMovie>? movies, CancellationToken cancellation)
    {
        await using var connection = await database.OpenConnectionAsync(cancellation);
        await using var transaction = await connection.BeginTransactionAsync(cancellation);
        await using var update = new NpgsqlCommand("SELECT platform.api_finish_tmdb_sync($1, $2, $3, $4, $5)",
            connection, transaction);
        update.Parameters.AddWithValue(lease);
        update.Parameters.AddWithValue(delay);
        update.Parameters.AddWithValue(NpgsqlDbType.Text, (object?)error ?? DBNull.Value);
        update.Parameters.AddWithValue(NpgsqlDbType.Integer, (object?)failures ?? DBNull.Value);
        update.Parameters.AddWithValue(FailureThreshold);
        if (await update.ExecuteScalarAsync(cancellation) is not true)
            return false;

        if (movies is not null)
            await catalog.ReplacePopularAsync(transaction, movies, cancellation);
        await transaction.CommitAsync(cancellation);
        return true;
    }
}
