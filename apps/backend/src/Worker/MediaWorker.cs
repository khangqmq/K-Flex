using Amazon.Runtime;
using Amazon.S3;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netflix.Modules.Media;
using Npgsql;

namespace Netflix.Worker;

internal sealed class MediaWorker(MediaStore store, MediaStorage storage, ILogger<MediaWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        var scratchRoot = Directory.CreateDirectory(Path.Combine(Path.GetTempPath(), "kflex-media-worker"));
        using var scratchOwner = File.Open(Path.Combine(scratchRoot.FullName, ".lock"),
            FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);
        foreach (var previousAttempt in scratchRoot.EnumerateDirectories("encode-*"))
            DeleteScratch(previousAttempt);

        await Task.WhenAll(EncodeLoopAsync(scratchRoot, stoppingToken), CleanupLoopAsync(stoppingToken));
    }

    private async Task EncodeLoopAsync(DirectoryInfo scratchRoot, CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var job = await store.ClaimAsync(stoppingToken);
                if (job is not null)
                {
                    await EncodeAsync(scratchRoot, job, stoppingToken);
                    continue;
                }
            }
            catch (NpgsqlException error)
            {
                logger.LogWarning("Media job polling failed ({ErrorType})", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(2), stoppingToken);
        }
    }

    private async Task EncodeAsync(DirectoryInfo scratchRoot, EncodeJob job, CancellationToken stoppingToken)
    {
        using var leaseLost = new CancellationTokenSource();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken, leaseLost.Token);
        timeout.CancelAfter(TimeSpan.FromMinutes(35));
        var cancellation = timeout.Token;
        using var stopRenewal = CancellationTokenSource.CreateLinkedTokenSource(cancellation);
        var renewal = RenewLeaseAsync(job, leaseLost, stopRenewal.Token);
        DirectoryInfo? scratch = null;
        try
        {
            scratch = scratchRoot.CreateSubdirectory($"encode-{job.LeaseToken:N}");
            if (string.IsNullOrEmpty(job.ETag))
                throw new InvalidDataException("Media source has no recorded ETag.");

            await using (var file = File.Create(Path.Combine(scratch.FullName, "source")))
                await storage.DownloadAsync(job.SourceKey, job.ExpectedBytes, job.ETag, file, cancellation);

            var durationMs = await MediaEncoder.EncodeAsync(scratch.FullName, cancellation);
            foreach (var path in Directory.EnumerateFiles(scratch.FullName))
            {
                var contentType = Path.GetExtension(path) switch
                {
                    ".m3u8" => "application/vnd.apple.mpegurl",
                    ".ts" => "video/mp2t",
                    ".bin" => "application/octet-stream",
                    _ => null
                };
                if (contentType is not null)
                    await storage.UploadOutputAsync(job.OutputPrefix + Path.GetFileName(path), path, contentType, cancellation);
            }

            if (!await store.PublishAsync(job, durationMs, cancellation))
                logger.LogWarning("Media job lost its lease before publishing {AssetId}", job.AssetId);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception) when (leaseLost.IsCancellationRequested)
        {
            logger.LogWarning("Media job stopped after losing its lease {AssetId}", job.AssetId);
        }
        catch (OperationCanceledException) when (timeout.IsCancellationRequested)
        {
            await RecordFailureAsync(job, "encode_timeout", true, stoppingToken);
        }
        catch (Exception error) when (error is InvalidDataException or System.Text.Json.JsonException or KeyNotFoundException)
        {
            await RecordFailureAsync(job, "invalid_video", false, stoppingToken);
        }
        catch (AmazonS3Exception error) when ((int)error.StatusCode is 404 or 412)
        {
            await RecordFailureAsync(job, "source_changed", false, stoppingToken);
        }
        catch (Exception error) when (error is AmazonServiceException or HttpRequestException or IOException
            or System.ComponentModel.Win32Exception or UnauthorizedAccessException)
        {
            await RecordFailureAsync(job, "media_unavailable", true, stoppingToken);
        }
        finally
        {
            await stopRenewal.CancelAsync();
            await renewal;
            DeleteScratch(scratch);
        }
    }

    private void DeleteScratch(DirectoryInfo? scratch)
    {
        try
        {
            scratch?.Delete(recursive: true);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning("Media workspace cleanup failed ({ErrorType})", error.GetType().Name);
        }
    }

    private async Task RenewLeaseAsync(EncodeJob job, CancellationTokenSource leaseLost, CancellationToken cancellation)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(10));
        try
        {
            while (await timer.WaitForNextTickAsync(cancellation))
            {
                if (await store.RenewAsync(job, cancellation))
                    continue;
                if (!cancellation.IsCancellationRequested)
                    await leaseLost.CancelAsync();
                return;
            }
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // Encoding finished or the worker is stopping.
        }
        catch (NpgsqlException error)
        {
            if (!cancellation.IsCancellationRequested)
            {
                logger.LogWarning("Could not renew the media lease ({ErrorType})", error.GetType().Name);
                await leaseLost.CancelAsync();
            }
        }
    }

    private async Task RecordFailureAsync(EncodeJob job, string code, bool retry, CancellationToken cancellation)
    {
        logger.LogWarning("Media job {AssetId} stopped with {ErrorCode}", job.AssetId, code);
        await store.FailAsync(job, code, retry, cancellation);
    }

    private async Task CleanupLoopAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
            timeout.CancelAfter(TimeSpan.FromMinutes(2));
            var cancellation = timeout.Token;
            try
            {
                await store.AbandonExpiredUploadsAsync(cancellation);
                var source = await store.FindAbandonedSourceAsync(cancellation);
                if (source is not null)
                {
                    await storage.DeleteSourceAsync(source.Value.Key, cancellation);
                    await store.ConfirmSourceDeletedAsync(source.Value.Id, cancellation);
                }

                var attempt = await store.FindExpiredAttemptAsync(cancellation);
                if (attempt is not null)
                {
                    await storage.DeleteAttemptAsync(attempt.Value.Prefix, cancellation);
                    await store.RecordAttemptSweepAsync(attempt.Value.LeaseToken, cancellation);
                }

                if (source is not null || attempt is not null)
                    continue;
            }
            catch (Exception error) when (!stoppingToken.IsCancellationRequested &&
                error is NpgsqlException or AmazonServiceException or HttpRequestException or OperationCanceledException or IOException)
            {
                logger.LogWarning("Media cleanup failed ({ErrorType})", error.GetType().Name);
            }
            await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
        }
    }
}
