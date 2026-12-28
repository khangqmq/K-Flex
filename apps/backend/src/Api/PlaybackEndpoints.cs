using System.Security.Claims;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Mvc;
using Netflix.Modules.Activity;
using Netflix.Modules.Identity;
using Netflix.Modules.Media;
using Netflix.Modules.Playback;
using StackExchange.Redis;

namespace Netflix.Api;

internal static partial class PlaybackEndpoints
{
    internal const string Path = "/api/playback";
    internal sealed record ProgressRoute;
    private sealed record StartRequest(Guid ProfileId, Guid DeviceId);
    private sealed record ProgressRequest(long PositionMs, long Sequence, bool Completed);

    public static void MapPlayback(this WebApplication app)
    {
        var group = app.MapGroup(Path).WithMetadata(new RequestSizeLimitAttribute(8192));
        group.MapPost("/movies/{movieId:guid}/sessions", Start)
            .RequireAuthorization(AuthEndpoints.VerifiedEmailPolicy);
        group.MapPost("/sessions/{sessionId}/progress", Report).WithMetadata(new ProgressRoute()).RequireAuthorization();
        group.MapDelete("/sessions/{sessionId}", Close).RequireAuthorization();
        group.MapGet("/streams/{sessionId}/{objectName}", Stream);
    }

    private static async Task<IResult> Start(Guid movieId, StartRequest request, HttpContext http,
        PlaybackStore store, PlaybackLeases leases, ActivityStore activity, ProgressBuffer buffer,
        CancellationToken cancellation)
    {
        if (request.ProfileId == Guid.Empty || request.DeviceId == Guid.Empty)
            return Results.Problem(statusCode: 400, title: "Choose a profile and a device.");
        var account = Account(http.User);
        if (await store.PaidThrough(account, cancellation) is null)
            return PremiumRequired();
        if (await store.Source(account, request.ProfileId, movieId, cancellation) is not { } source)
            return Results.Problem(statusCode: 404, title: "This film is unavailable for this profile.");
        if (http.RequestServices.GetService<MediaStorage>() is null)
            return Results.Problem(statusCode: 503, title: "Video storage is unavailable.");

        var token = AccountToken.Create();
        var lease = new PlaybackLease(account, request.DeviceId, request.ProfileId, movieId,
            source.Key, source.Epoch, source.DurationMs);
        long position;
        try
        {
            var pending = await buffer.ForMovie(request.ProfileId, movieId);
            position = await activity.ResumePosition(request.ProfileId, movieId, pending, cancellation);
            if (!await leases.Open(token, lease, source.PaidThrough))
                return Results.Problem(statusCode: 409, title: "Your Premium plan already has two active devices.");
        }
        catch (RedisException)
        {
            return Results.Problem(statusCode: 503, title: "Playback is temporarily unavailable.");
        }
        var fileName = source.Key[(source.Key.LastIndexOf('/') + 1)..];
        return Results.Ok(new
        {
            sessionId = token,
            playlistUrl = $"{Path}/streams/{token}/{fileName}",
            positionMs = Math.Min(position, source.DurationMs)
        });
    }

    private static async Task<IResult> Report(string sessionId, ProgressRequest request, HttpContext http, PlaybackLeases leases)
    {
        if (request.PositionMs < 0 || request.Sequence < 1)
            return Results.Problem(statusCode: 400, title: "Invalid playback position or sequence.");
        if (http.Features.Get<PlaybackReporter>() is not { } reporter)
            return Results.Unauthorized();
        try
        {
            var status = await leases.Report(sessionId, reporter, request.Sequence, request.PositionMs, request.Completed);
            return status == 403 ? PremiumRequired() : Results.StatusCode(status);
        }
        catch (RedisException)
        {
            return Results.Problem(statusCode: 503, title: "Playback progress is temporarily unavailable.");
        }
    }

    private static async Task<IResult> Close(string sessionId, ClaimsPrincipal user, PlaybackLeases leases)
    {
        if (await leases.Find(sessionId) is { } lease && lease.Account == Account(user))
            await leases.Close(sessionId, lease);
        return Results.NoContent();
    }

    private static async Task<IResult> Stream(string sessionId, string objectName, HttpContext http, PlaybackLeases leases)
    {
        if (!PlaybackObjectName().IsMatch(objectName) || await leases.Find(sessionId) is not { } lease)
            return Results.NotFound();
        if (http.RequestServices.GetService<MediaStorage>() is not { } storage)
            return Results.Problem(statusCode: 503, title: "Video storage is unavailable.");
        var directory = lease.MasterKey[..(lease.MasterKey.LastIndexOf('/') + 1)];
        var url = storage.GetReadUrl(directory + objectName);
        http.Response.Headers["X-Accel-Redirect"] = $"/_media/{url.Scheme}/{url.Authority}{url.PathAndQuery}";
        return Results.Empty;
    }

    private static Guid Account(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static IResult PremiumRequired() => Results.Problem(statusCode: 403, title: "An active Premium plan is required.");

    [GeneratedRegex(@"\A(?:master\.m3u8|v[0-3]\.m3u8|v[0-3]_[0-9]+\.ts|key[0-3]\.bin)\z", RegexOptions.CultureInvariant)]
    private static partial Regex PlaybackObjectName();
}
