using Amazon.Runtime;
using Microsoft.AspNetCore.Mvc;
using Netflix.Modules.Media;

namespace Netflix.Api;

internal static class MediaEndpoints
{
    internal const string Path = "/api/admin/media";
    private sealed record StartUpload(long SizeBytes);

    public static void MapMedia(this WebApplication app)
    {
        var admin = app.MapGroup(Path).RequireAuthorization(policy => policy.RequireRole("admin"));
        admin.MapPost("/movies/{movieId:guid}/uploads", async (Guid movieId, StartUpload request, MediaStore store,
            IServiceProvider services, CancellationToken cancellation) =>
        {
            var storage = services.GetService<MediaStorage>();
            var settings = services.GetService<MediaSettings>();
            if (storage is null || settings is null)
                return Results.Problem(statusCode: 503, title: "Media uploads are unavailable.");

            if (request.SizeBytes <= 0 || request.SizeBytes > settings.MaxUploadBytes)
                return Results.Problem(statusCode: 400, title: $"Upload a file between 1 and {settings.MaxUploadBytes} bytes.");

            var assetId = Guid.NewGuid();
            var key = $"uploads/{assetId:N}.source";
            var now = DateTime.UtcNow;
            try
            {
                await storage.PrepareUploadAsync(cancellation);
                var uploadUrl = storage.GetUploadUrl(key, request.SizeBytes, now.AddMinutes(15));
                if (!await store.CreateAsync(movieId, assetId, key, request.SizeBytes, now.AddHours(24), cancellation))
                    return Results.NotFound();

                return Results.Ok(new { assetId, uploadUrl, contentType = MediaStorage.SourceContentType });
            }
            catch (Exception error) when (error is AmazonServiceException or HttpRequestException)
            {
                return Results.Problem(statusCode: 503, title: "Media storage is unavailable.");
            }
        }).WithMetadata(new RequestSizeLimitAttribute(4096));

        admin.MapPost("/uploads/{assetId:guid}/complete", async (Guid assetId, MediaStore store,
            IServiceProvider services, CancellationToken cancellation) =>
        {
            var asset = await store.FindAsync(assetId, cancellation);
            if (asset is null)
                return Results.NotFound();
            if (asset.State is "uploaded" or "processing" or "ready" or "failed")
                return Results.NoContent();
            if (asset.State == "abandoned" || asset.ExpiresAt <= DateTime.UtcNow)
                return Results.Problem(statusCode: 410, title: "The media upload expired.");

            var storage = services.GetService<MediaStorage>();
            if (storage is null)
                return Results.Problem(statusCode: 503, title: "Media uploads are unavailable.");

            try
            {
                var etag = await storage.MatchUploadAsync(asset.SourceKey, asset.ExpectedBytes, cancellation);
                if (string.IsNullOrEmpty(etag))
                    return Results.Problem(statusCode: 409, title: "Complete the file upload before submitting it.");
                if (await store.CompleteAsync(assetId, etag, cancellation))
                    return Results.NoContent();

                var latest = await store.FindAsync(assetId, cancellation);
                return latest?.State is "uploaded" or "processing" or "ready" or "failed"
                    ? Results.NoContent()
                    : Results.Problem(statusCode: 410, title: "The media upload expired.");
            }
            catch (Exception error) when (error is AmazonServiceException or HttpRequestException)
            {
                return Results.Problem(statusCode: 503, title: "Media storage is unavailable.");
            }
        });

        admin.MapGet("/uploads/{assetId:guid}", async (Guid assetId, MediaStore store, CancellationToken cancellation) =>
        {
            var asset = await store.FindAsync(assetId, cancellation);
            return asset is null ? Results.NotFound() : Results.Ok(new { asset.State, asset.ErrorCode });
        });
    }
}
