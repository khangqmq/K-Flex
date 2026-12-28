using System.Net.Http.Headers;
using System.Net.Mail;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Netflix.Modules.Activity;
using Netflix.Modules.Catalog;
using Netflix.Modules.Media;
using Netflix.Platform;
using Netflix.Worker;
using Npgsql;
using StackExchange.Redis;

var tmdbOnce = args is ["tmdb-sync-once"];
var demoMail = args is ["send-demo-mail"];
var builder = Host.CreateApplicationBuilder(tmdbOnce || demoMail ? [] : args);
builder.Logging.ClearProviders().AddJsonConsole();
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
    builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.")));
builder.Services.AddHostedService<SampleJobWorker>();
if (!tmdbOnce && !demoMail && builder.Configuration.GetConnectionString("ProgressRedis") is { } progressRedis)
{
    builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
    {
        var options = ConfigurationOptions.Parse(progressRedis);
        options.AbortOnConnectFail = false;
        options.ConnectTimeout = 2000;
        options.AsyncTimeout = 2000;
        return ConnectionMultiplexer.Connect(options);
    });
    builder.Services.AddSingleton<ProgressBuffer>();
    builder.Services.AddSingleton<ActivityStore>();
    builder.Services.AddHostedService<ProgressFlushWorker>();
}
var mediaSettings = MediaSettings.FromConfiguration(builder.Configuration);
if (!tmdbOnce && !demoMail && mediaSettings is not null)
{
    builder.Services.AddSingleton(mediaSettings);
    builder.Services.AddSingleton<MediaStore>();
    builder.Services.AddSingleton<MediaStorage>();
    builder.Services.AddHostedService<MediaWorker>();
}
builder.Services.AddSingleton<MailDeliveryMetrics>();
if (!tmdbOnce && !demoMail && !string.IsNullOrWhiteSpace(builder.Configuration["Mail:Host"]))
{
    builder.Services.AddSingleton(AccountEmailSettings.FromConfiguration(builder.Configuration));
    builder.Services.AddHostedService<AccountEmailWorker>();
}
var tmdbToken = builder.Configuration["Tmdb:ReadToken"]?.Trim();
if (!string.IsNullOrEmpty(tmdbToken))
{
    var baseUrl = builder.Configuration["Tmdb:BaseUrl"] ?? "https://api.themoviedb.org/3/";
    builder.Services.AddSingleton(_ =>
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            BaseAddress = new Uri(baseUrl.TrimEnd('/') + "/"),
            Timeout = Timeout.InfiniteTimeSpan
        };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", tmdbToken);
        return client;
    });
    builder.Services.AddSingleton<TmdbClient>();
    builder.Services.AddSingleton<CatalogWriter>();
    builder.Services.AddSingleton<TmdbSyncWorker>();
    builder.Services.AddHostedService(services => services.GetRequiredService<TmdbSyncWorker>());
}

using var host = builder.Build();
if (demoMail)
{
    // The seed probe must never deliver to an external SMTP server.
    if (builder.Configuration["Mail:Host"] != "mailpit")
        throw new InvalidOperationException("The seed email requires the local Mailpit service.");
    using var message = new MailMessage("kflex@example.test", "viewer@example.test",
        "K-Flex local mail check", "This sample email was delivered by the K-Flex worker.");
    using var smtp = new SmtpClient("mailpit", 1025);
    using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
    var metrics = host.Services.GetRequiredService<MailDeliveryMetrics>();
    try
    {
        await smtp.SendMailAsync(message, timeout.Token);
    }
    catch (Exception error) when (error is SmtpException or OperationCanceledException)
    {
        await metrics.RecordAsync(false, CancellationToken.None);
        host.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Mail")
            .LogWarning("Local email delivery failed ({ErrorType})", error.GetType().Name);
        Environment.ExitCode = 1;
        return;
    }
    await metrics.RecordAsync(true, CancellationToken.None);
    return;
}
if (tmdbOnce)
{
    if (string.IsNullOrEmpty(tmdbToken))
    {
        Console.Error.WriteLine("Tmdb:ReadToken is required.");
        Environment.ExitCode = 1;
        return;
    }
    Environment.ExitCode = await host.Services.GetRequiredService<TmdbSyncWorker>().RunOnceAsync(CancellationToken.None) ? 0 : 1;
    return;
}
await host.RunAsync();
