using System.Threading.Channels;
using Netflix.Modules.Playback;
using Npgsql;

namespace Netflix.Api;

internal sealed class ProgressAuthorization(PlaybackStore playback) : BackgroundService
{
    private sealed record Check(byte[] Hash, TaskCompletionSource<PlaybackReporter?> Reply);

    private readonly Channel<Check> queue = Channel.CreateBounded<Check>(new BoundedChannelOptions(2048)
    {
        SingleReader = true,
    });

    public async Task<PlaybackReporter?> Authenticate(byte[] hash, CancellationToken cancellation)
    {
        var reply = new TaskCompletionSource<PlaybackReporter?>(TaskCreationOptions.RunContinuationsAsynchronously);
        await queue.Writer.WriteAsync(new(hash, reply), cancellation);
        return await reply.Task.WaitAsync(cancellation);
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        const int maxBatch = 256;
        var batch = new List<Check>(maxBatch);
        while (await queue.Reader.WaitToReadAsync(stoppingToken))
        {
            // Share a current database snapshot across checks received in the same brief window.
            if (queue.Reader.Count < 8)
                await Task.Delay(2, stoppingToken);
            while (batch.Count < maxBatch && queue.Reader.TryRead(out var check))
                batch.Add(check);

            try
            {
                var results = await playback.AuthenticateReporters(batch.Select(check => check.Hash).ToArray(), stoppingToken);
                for (var i = 0; i < batch.Count; i++)
                    batch[i].Reply.SetResult(results[i]);
            }
            catch (NpgsqlException error)
            {
                foreach (var check in batch)
                    check.Reply.SetException(error);
            }
            batch.Clear();
        }
    }
}
