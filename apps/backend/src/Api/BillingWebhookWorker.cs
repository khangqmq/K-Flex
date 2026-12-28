using Netflix.Modules.Billing;
using Npgsql;

namespace Netflix.Api;

internal sealed class BillingWebhookWorker(IServiceScopeFactory scopes, ILogger<BillingWebhookWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromSeconds(1));
        while (await timer.WaitForNextTickAsync(stoppingToken))
        {
            try
            {
                await using var scope = scopes.CreateAsyncScope();
                var billing = scope.ServiceProvider.GetRequiredService<BillingService>();
                while (await billing.ProcessNextEventAsync(stoppingToken))
                {
                }
            }
            catch (NpgsqlException error)
            {
                logger.LogWarning("Could not process the billing webhook queue ({ErrorType})", error.GetType().Name);
            }
        }
    }
}
