using System.Diagnostics;
using System.Net;
using System.Net.Http.Headers;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Microsoft.AspNetCore.Diagnostics;
using Microsoft.AspNetCore.HttpOverrides;
using Netflix.Api;
using Netflix.Modules.Activity;
using Netflix.Modules.Billing;
using Netflix.Modules.Catalog;
using Netflix.Modules.Identity;
using Netflix.Modules.Media;
using Netflix.Modules.Playback;
using Netflix.Modules.Search;
using Npgsql;
using StackExchange.Redis;

var adminCommand = args.FirstOrDefault() == "create-admin";
var builder = WebApplication.CreateBuilder(adminCommand ? [] : args);
builder.Logging.ClearProviders().AddJsonConsole();
builder.Logging.AddFilter("Microsoft.AspNetCore.Hosting.Diagnostics", LogLevel.None);
builder.Logging.AddFilter("Microsoft.AspNetCore.Server.Kestrel", LogLevel.None);
builder.Logging.AddFilter("Microsoft.AspNetCore.Diagnostics.ExceptionHandlerMiddleware", LogLevel.None);
builder.Logging.AddFilter("System.Net.Http.HttpClient", LogLevel.None);
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
    builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.")));
var redisConnection = builder.Configuration.GetConnectionString("Redis");
var catalogRedisConnection = builder.Configuration.GetConnectionString("CatalogRedis") ?? redisConnection;
builder.Services.AddSingleton<IConnectionMultiplexer>(_ => ConnectRedis(redisConnection));
builder.Services.AddKeyedSingleton<IConnectionMultiplexer>("catalog", (_, _) => ConnectRedis(catalogRedisConnection));
builder.Services.AddKeyedSingleton<IConnectionMultiplexer>("progress", (_, _) =>
    ConnectRedis(builder.Configuration.GetConnectionString("ProgressRedis")));
builder.Services.AddSingleton(services =>
    new ProgressBuffer(services.GetRequiredKeyedService<IConnectionMultiplexer>("progress")));
builder.Services.AddSingleton<CatalogReader>();
builder.Services.AddSingleton<CatalogWriter>();
builder.Services.AddSingleton(services => new CatalogCache(
    services.GetRequiredKeyedService<IConnectionMultiplexer>("catalog"),
    services.GetRequiredService<OperationalMetrics>()));
builder.Services.AddSingleton<MovieSearch>();
builder.Services.AddSingleton<IdentityStore>();
builder.Services.AddSingleton<AccountEmailStore>();
builder.Services.AddSingleton<ProfileStore>();
builder.Services.AddSingleton<ActivityStore>();
builder.Services.AddSingleton<SubscriptionStore>();
builder.Services.AddSingleton<PlaybackStore>();
builder.Services.AddSingleton<ProgressAuthorization>();
builder.Services.AddHostedService(services => services.GetRequiredService<ProgressAuthorization>());
builder.Services.AddSingleton(services =>
    new PlaybackLeases(services.GetRequiredKeyedService<IConnectionMultiplexer>("progress")));
builder.Services.AddSingleton<MediaStore>();
var mediaSettings = MediaSettings.FromConfiguration(builder.Configuration);
if (mediaSettings is not null)
{
    builder.Services.AddSingleton(mediaSettings);
    builder.Services.AddSingleton<MediaStorage>();
}
builder.Services.AddSingleton<OperationalMetrics>();
var stripeKey = builder.Configuration["Stripe:TestSecretKey"]?.Trim();
builder.Services.AddSingleton(new BillingSettings(builder.Configuration["Stripe:PremiumPriceId"],
    builder.Configuration["Stripe:WebhookSecret"], builder.Configuration["Stripe:PublicOrigin"]));
builder.Services.AddScoped<BillingService>();
builder.Services.AddHostedService<BillingWebhookWorker>();
builder.Services.AddHttpClient<ISubscriptionCancellation, StripeCancellation>(ConfigureStripeClient)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
builder.Services.AddHttpClient<IBillingProvider, StripeBillingProvider>(ConfigureStripeClient)
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler { AllowAutoRedirect = false });
void ConfigureStripeClient(HttpClient client)
{
    client.BaseAddress = new Uri(builder.Configuration["Stripe:BaseUrl"] ?? "https://api.stripe.com/v1/");
    client.Timeout = TimeSpan.FromSeconds(5);
    if (stripeKey is not null && (stripeKey.StartsWith("sk_test_", StringComparison.Ordinal) ||
        stripeKey.StartsWith("rk_test_", StringComparison.Ordinal)))
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", stripeKey);
}
builder.Services.AddAuthentication()
    .AddScheme<AuthenticationSchemeOptions, AccessTokenHandler>(AccessTokenHandler.SchemeName, _ => { });
builder.Services.AddAuthorization(options => options.AddPolicy(AuthEndpoints.VerifiedEmailPolicy,
    policy => policy.RequireAuthenticatedUser().RequireClaim(AuthEndpoints.VerifiedEmailClaim, "true")));
if (IPAddress.TryParse(builder.Configuration["Auth:TrustedProxy"], out var proxyAddress))
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor;
        options.KnownProxies.Add(proxyAddress);
    });
}
builder.Services.AddHealthChecks().AddCheck<InfrastructureHealthCheck>("infrastructure",
    tags: ["ready"], timeout: TimeSpan.FromSeconds(4));

var app = builder.Build();
if (adminCommand)
{
    Environment.ExitCode = await AuthEndpoints.CreateAdmin(app.Services, args);
    return;
}

app.UseForwardedHeaders();
app.UseRouting();
var metrics = app.Services.GetRequiredService<OperationalMetrics>();
app.Use(async (context, next) =>
{
    var requestId = Guid.NewGuid().ToString("N");
    context.TraceIdentifier = requestId;
    var route = (context.GetEndpoint() as RouteEndpoint)?.RoutePattern.RawText ?? "unmatched";
    context.Response.OnStarting(() =>
    {
        context.Response.Headers["X-Request-ID"] = requestId;
        return Task.CompletedTask;
    });
    if (context.Request.Path.StartsWithSegments(AuthEndpoints.Path) ||
        context.Request.Path.StartsWithSegments("/api/billing") ||
        context.Request.Path.StartsWithSegments(PlaybackEndpoints.Path) ||
        context.Request.Path.StartsWithSegments(ProfileEndpoints.Path) ||
        context.Request.Path.StartsWithSegments(CatalogAdminEndpoints.Path))
        context.Response.OnStarting(() =>
        {
            context.Response.Headers.CacheControl = "no-store";
            return Task.CompletedTask;
        });
    var started = Stopwatch.GetTimestamp();
    await next(context);
    if (route == "/metrics")
        return;
    var method = context.Request.Method is "GET" or "HEAD" or "POST" or "PUT" or "PATCH" or "DELETE" or "OPTIONS"
        ? context.Request.Method : "OTHER";
    metrics.Request(route, method, context.Response.StatusCode);
    if (context.Response.StatusCode != 204 ||
        context.GetEndpoint()?.Metadata.GetMetadata<PlaybackEndpoints.ProgressRoute>() is null || Random.Shared.Next(100) == 0)
    {
        app.Logger.LogInformation("Request {RequestId} {Method} {Route} {StatusCode} in {DurationMs} ms",
            requestId, method, route, context.Response.StatusCode,
            Stopwatch.GetElapsedTime(started).TotalMilliseconds);
    }
});
app.UseExceptionHandler(errors => errors.Run(context =>
{
    var failure = context.Features.Get<IExceptionHandlerFeature>()?.Error;
    app.Logger.LogError("Request {RequestId} failed ({ErrorType})", context.TraceIdentifier, failure?.GetType().Name);
    if (failure is CatalogCacheBusyException)
        return Results.Problem(statusCode: 503, title: "Catalog temporarily unavailable. Try again.").ExecuteAsync(context);
    return Results.Problem(statusCode: context.Response.StatusCode).ExecuteAsync(context);
}));
app.UseStatusCodePages(status => Results.Problem(statusCode: status.HttpContext.Response.StatusCode)
    .ExecuteAsync(status.HttpContext));
app.UseAuthentication();
app.UseAuthorization();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions
{
    Predicate = check => check.Tags.Contains("ready"),
    ResponseWriter = (context, report) => context.Response.StatusCode >= 400
        ? Results.Problem(statusCode: context.Response.StatusCode, title: "Service is not ready.").ExecuteAsync(context)
        : context.Response.WriteAsync(report.Status.ToString())
});
app.MapGet("/api/system", () => Results.Ok(new { status = "online" }));
app.MapCatalog();
app.MapCatalogAdmin();
app.MapSearch();
app.MapAuth();
app.MapProfiles();
app.MapMedia();
app.MapPlayback();
app.MapBilling();
app.MapGet("/metrics", (OperationalMetrics exporter, CancellationToken cancellation) => exporter.ExportAsync(cancellation));
app.Run();

static IConnectionMultiplexer ConnectRedis(string? connectionString)
{
    var options = ConfigurationOptions.Parse(connectionString
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is required."));
    options.AbortOnConnectFail = false;
    options.ConnectTimeout = 2000;
    options.AsyncTimeout = 500;
    return ConnectionMultiplexer.Connect(options);
}
