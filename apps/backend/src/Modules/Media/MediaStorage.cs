using System.Globalization;
using System.Net;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Configuration;

namespace Netflix.Modules.Media;

public sealed record MediaSettings(Uri Endpoint, Uri UploadEndpoint, string Bucket, string AccessKey,
    string SecretKey, string Region, long MaxUploadBytes, bool CreateBucket)
{
    public static MediaSettings? FromConfiguration(IConfiguration configuration)
    {
        if (string.IsNullOrWhiteSpace(configuration["Media:Endpoint"]))
            return null;

        var endpoint = ReadEndpoint(configuration["Media:Endpoint"]);
        var uploadEndpoint = ReadEndpoint(configuration["Media:UploadEndpoint"] ?? endpoint.AbsoluteUri);
        var createBucket = configuration["Media:CreateBucket"] == "true";
        if (createBucket && endpoint.Host != "storage" && !endpoint.IsLoopback)
            throw new InvalidOperationException("Media bucket auto-creation requires local storage.");

        const long maxSinglePutBytes = 5L * 1024 * 1024 * 1024;
        var configuredSize = configuration["Media:MaxUploadBytes"] ?? "2147483648";
        if (!long.TryParse(configuredSize, CultureInfo.InvariantCulture, out var maxUploadBytes) ||
            maxUploadBytes is <= 0 or > maxSinglePutBytes)
            throw new InvalidOperationException("Media:MaxUploadBytes must be between 1 and 5 GiB in bytes.");

        return new MediaSettings(endpoint, uploadEndpoint, configuration["Media:Bucket"] ?? "kflex-media",
            Required(configuration, "Media:AccessKey"), Required(configuration, "Media:SecretKey"),
            configuration["Media:Region"] ?? "us-east-1", maxUploadBytes, createBucket);
    }

    private static string Required(IConfiguration configuration, string name) =>
        configuration[name] is { Length: > 0 } value ? value :
            throw new InvalidOperationException($"{name} is required for media storage.");

    private static Uri ReadEndpoint(string? value) =>
        Uri.TryCreate(value, UriKind.Absolute, out var uri) && uri.Scheme is "https" or "http" &&
        uri.AbsolutePath == "/" && uri.Query == "" && uri.Fragment == "" && uri.UserInfo == "" ? uri :
            throw new InvalidOperationException("Media storage endpoint must be an HTTP or HTTPS origin.");
}

public sealed class MediaStorage : IDisposable
{
    public const string SourceContentType = "application/octet-stream";
    private readonly MediaSettings settings;
    private readonly AmazonS3Client storage;
    private readonly AmazonS3Client uploads;
    private readonly SemaphoreSlim bucketLock = new(1);
    private bool bucketReady;

    public MediaStorage(MediaSettings settings)
    {
        this.settings = settings;
        storage = CreateClient(settings.Endpoint);
        uploads = settings.UploadEndpoint == settings.Endpoint ? storage : CreateClient(settings.UploadEndpoint);
    }

    private AmazonS3Client CreateClient(Uri endpoint) => new(settings.AccessKey, settings.SecretKey, new AmazonS3Config
    {
        ServiceURL = endpoint.AbsoluteUri,
        AuthenticationRegion = settings.Region,
        ForcePathStyle = true,
        RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED
    });

    public async Task PrepareUploadAsync(CancellationToken cancellation)
    {
        if (!settings.CreateBucket)
            return;

        await bucketLock.WaitAsync(cancellation);
        try
        {
            if (bucketReady)
                return;

            try
            {
                await storage.PutBucketAsync(new PutBucketRequest { BucketName = settings.Bucket }, cancellation);
            }
            catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.Conflict &&
                error.ErrorCode is "BucketAlreadyOwnedByYou" or "BucketAlreadyExists")
            {
                await storage.GetBucketLocationAsync(settings.Bucket, cancellation);
            }
            bucketReady = true;
        }
        finally
        {
            bucketLock.Release();
        }
    }

    public Uri GetUploadUrl(string key, long bytes, DateTime expiresAt)
    {
        var request = new GetPreSignedUrlRequest
        {
            BucketName = settings.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Expires = expiresAt,
            ContentType = SourceContentType,
            Protocol = settings.UploadEndpoint.Scheme == "http" ? Protocol.HTTP : Protocol.HTTPS
        };
        request.Headers.ContentLength = bytes;
        return new Uri(uploads.GetPreSignedURL(request));
    }

    public Uri GetReadUrl(string key) => new(storage.GetPreSignedURL(new GetPreSignedUrlRequest
    {
        BucketName = settings.Bucket,
        Key = key,
        Expires = DateTime.UtcNow.AddMinutes(1),
        Protocol = settings.Endpoint.Scheme == "http" ? Protocol.HTTP : Protocol.HTTPS
    }));

    public async Task<string?> MatchUploadAsync(string key, long bytes, CancellationToken cancellation)
    {
        try
        {
            var metadata = await storage.GetObjectMetadataAsync(settings.Bucket, key, cancellation);
            return metadata.ContentLength == bytes && metadata.Headers.ContentType == SourceContentType
                ? metadata.ETag : null;
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }
    }

    public async Task DownloadAsync(string key, long bytes, string etag, Stream destination, CancellationToken cancellation)
    {
        using var response = await storage.GetObjectAsync(new GetObjectRequest
        {
            BucketName = settings.Bucket,
            Key = key,
            EtagToMatch = etag
        }, cancellation);
        if (response.ContentLength != bytes)
            throw new InvalidDataException("Media source size changed after upload.");
        await response.ResponseStream.CopyToAsync(destination, cancellation);
        if (destination.Length != bytes)
            throw new InvalidDataException("Media source length did not match storage headers.");
    }

    public Task UploadOutputAsync(string key, string path, string contentType, CancellationToken cancellation) =>
        storage.PutObjectAsync(new PutObjectRequest
        {
            BucketName = settings.Bucket,
            Key = key,
            FilePath = path,
            ContentType = contentType,
            UseChunkEncoding = false
        }, cancellation);

    public async Task DeleteSourceAsync(string key, CancellationToken cancellation)
    {
        try
        {
            await storage.DeleteObjectAsync(settings.Bucket, key, cancellation);
        }
        catch (AmazonS3Exception error) when (error.StatusCode == HttpStatusCode.NotFound)
        {
            // The upload never reached storage or was already deleted.
        }
    }

    public async Task DeleteAttemptAsync(string prefix, CancellationToken cancellation)
    {
        while (true)
        {
            var page = await storage.ListObjectsV2Async(new ListObjectsV2Request
            {
                BucketName = settings.Bucket,
                Prefix = prefix
            }, cancellation);
            if (page.S3Objects is not { Count: > 0 } objects)
                return;
            foreach (var item in objects)
                await storage.DeleteObjectAsync(settings.Bucket, item.Key, cancellation);
        }
    }

    public void Dispose()
    {
        if (uploads != storage)
            uploads.Dispose();
        storage.Dispose();
        bucketLock.Dispose();
    }
}
