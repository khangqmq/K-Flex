using System.Diagnostics;
using Microsoft.AspNetCore.Diagnostics.HealthChecks;
using Netflix.Api;
using Npgsql;
using StackExchange.Redis;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.ClearProviders().AddJsonConsole();
builder.Services.AddProblemDetails();
builder.Services.AddSingleton(_ => NpgsqlDataSource.Create(
    builder.Configuration.GetConnectionString("Postgres")
    ?? throw new InvalidOperationException("ConnectionStrings:Postgres is required.")));
builder.Services.AddSingleton<IConnectionMultiplexer>(_ =>
{
    var redis = ConfigurationOptions.Parse(builder.Configuration.GetConnectionString("Redis")
        ?? throw new InvalidOperationException("ConnectionStrings:Redis is required."));
    redis.AbortOnConnectFail = false;
    redis.ConnectTimeout = 2000;
    return ConnectionMultiplexer.Connect(redis);
});
builder.Services.AddHealthChecks().AddCheck<InfrastructureHealthCheck>("infrastructure",
    tags: ["ready"], timeout: TimeSpan.FromSeconds(4));

var app = builder.Build();
long requestCount = 0;
app.Use(async (context, next) =>
{
    var requestId = Activity.Current?.TraceId.ToString() ?? context.TraceIdentifier;
    context.Response.Headers["X-Request-ID"] = requestId;
    var started = Stopwatch.GetTimestamp();
    await next(context);
    Interlocked.Increment(ref requestCount);
    app.Logger.LogInformation("Request {RequestId} {Method} {StatusCode} in {DurationMs} ms",
        requestId, context.Request.Method, context.Response.StatusCode,
        Stopwatch.GetElapsedTime(started).TotalMilliseconds);
});
app.UseExceptionHandler();
app.UseStatusCodePages();
app.MapHealthChecks("/health/live", new HealthCheckOptions { Predicate = _ => false });
app.MapHealthChecks("/health/ready", new HealthCheckOptions { Predicate = check => check.Tags.Contains("ready") });
app.MapGet("/api/system", () => Results.Ok(new { status = "online" }));
app.MapGet("/metrics", () => Results.Text(FormattableString.Invariant(
    $"# TYPE netflix_http_requests_total counter\nnetflix_http_requests_total {Interlocked.Read(ref requestCount)}\n"),
    "text/plain; version=0.0.4"));
app.Run();
