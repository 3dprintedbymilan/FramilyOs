using Amazon;
using Amazon.Runtime;
using Amazon.S3;
using Amazon.S3.Model;
using Microsoft.Extensions.Options;

namespace Framily.Api.Shared.Storage;

public sealed class StorageOptions
{
    public string? ServiceUrl { get; set; }
    public string Region { get; set; } = "eu-west-1";
    public string Bucket { get; set; } = "framily-media";
    public string AccessKey { get; set; } = "";
    public string SecretKey { get; set; } = "";
    public bool ForcePathStyle { get; set; } = true;
    public long MaxImageBytes { get; set; } = 15 * 1024 * 1024;
    public long MaxVideoBytes { get; set; } = 500L * 1024 * 1024;
    public int DownloadUrlMinutes { get; set; } = 15;

    public TimeSpan DownloadUrlLifetime => TimeSpan.FromMinutes(Math.Clamp(DownloadUrlMinutes, 1, 60));
}

public sealed record PresignedUpload(Uri Url, string Key, string ContentType, DateTimeOffset ExpiresAt, IReadOnlyDictionary<string, string>? Headers = null);

public interface IMediaStorage
{
    Task EnsureReadyAsync(CancellationToken cancellationToken);

    PresignedUpload CreateUploadUrl(string key, string contentType, long sizeBytes, TimeSpan lifetime);

    Uri CreateDownloadUrl(string key, TimeSpan lifetime);

    Task<bool> ExistsAsync(string key, CancellationToken cancellationToken);

    Task DeleteAsync(string key, CancellationToken cancellationToken);
}

public static class MediaRules
{
    private static readonly HashSet<string> ImageTypes = ["image/jpeg", "image/png", "image/webp", "image/heic"];
    private static readonly HashSet<string> VideoTypes = ["video/mp4", "video/quicktime", "video/webm"];
    private static readonly HashSet<string> ThumbnailTypes = ["image/jpeg", "image/webp"];

    public const long MaxThumbnailBytes = 1024 * 1024;

    public static bool IsImage(string? contentType) => contentType is not null && ImageTypes.Contains(contentType);

    public static bool IsVideo(string? contentType) => contentType is not null && VideoTypes.Contains(contentType);

    public static bool IsThumbnail(string? contentType) => contentType is not null && ThumbnailTypes.Contains(contentType);

    public static void Validate(StorageOptions options, string contentType, long sizeBytes)
    {
        var limit = ImageTypes.Contains(contentType) ? options.MaxImageBytes
            : VideoTypes.Contains(contentType) ? options.MaxVideoBytes
            : throw new ArgumentException($"Content type {contentType} is not allowed.", nameof(contentType));

        if (sizeBytes <= 0 || sizeBytes > limit)
        {
            throw new ArgumentOutOfRangeException(nameof(sizeBytes), $"Size must be between 1 and {limit} bytes.");
        }
    }
}

public sealed class S3MediaStorage(IAmazonS3 s3, IOptions<StorageOptions> options, TimeProvider clock) : IMediaStorage
{
    private readonly StorageOptions settings = options.Value;

    public async Task EnsureReadyAsync(CancellationToken cancellationToken)
    {
        var buckets = await s3.ListBucketsAsync(cancellationToken);
        if (buckets.Buckets?.Any(bucket => bucket.BucketName == settings.Bucket) != true)
        {
            await s3.PutBucketAsync(new PutBucketRequest { BucketName = settings.Bucket }, cancellationToken);
        }
    }

    public PresignedUpload CreateUploadUrl(string key, string contentType, long sizeBytes, TimeSpan lifetime)
    {
        MediaRules.Validate(settings, contentType, sizeBytes);
        var expires = clock.GetUtcNow().Add(lifetime);
        var url = s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = settings.Bucket,
            Key = key,
            Verb = HttpVerb.PUT,
            Protocol = PresignProtocol(),
            ContentType = contentType,
            Expires = expires.UtcDateTime,
        });
        return new PresignedUpload(new Uri(url), key, contentType, expires);
    }

    public Uri CreateDownloadUrl(string key, TimeSpan lifetime)
    {
        var url = s3.GetPreSignedURL(new GetPreSignedUrlRequest
        {
            BucketName = settings.Bucket,
            Key = key,
            Verb = HttpVerb.GET,
            Protocol = PresignProtocol(),
            Expires = clock.GetUtcNow().Add(lifetime).UtcDateTime,
        });
        return new Uri(url);
    }

    private Protocol PresignProtocol() =>
        Uri.TryCreate(settings.ServiceUrl, UriKind.Absolute, out var serviceUri) && serviceUri.Scheme == Uri.UriSchemeHttp
            ? Protocol.HTTP
            : Protocol.HTTPS;

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await s3.GetObjectMetadataAsync(settings.Bucket, key, cancellationToken);
            return true;
        }
        catch (AmazonS3Exception exception) when (exception.StatusCode == System.Net.HttpStatusCode.NotFound)
        {
            return false;
        }
    }

    public Task DeleteAsync(string key, CancellationToken cancellationToken) =>
        s3.DeleteObjectAsync(settings.Bucket, key, cancellationToken);
}

public static class StorageRegistration
{
    public static IServiceCollection AddFramilyStorage(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<StorageOptions>(configuration.GetSection("Storage"));
        services.AddSingleton<IAmazonS3>(provider =>
        {
            var settings = provider.GetRequiredService<IOptions<StorageOptions>>().Value;
            var config = new AmazonS3Config
            {
                ForcePathStyle = settings.ForcePathStyle,
                RequestChecksumCalculation = RequestChecksumCalculation.WHEN_REQUIRED,
                ResponseChecksumValidation = ResponseChecksumValidation.WHEN_REQUIRED,
            };
            if (!string.IsNullOrWhiteSpace(settings.ServiceUrl))
            {
                config.ServiceURL = settings.ServiceUrl;
                config.AuthenticationRegion = settings.Region;
            }
            else
            {
                config.RegionEndpoint = RegionEndpoint.GetBySystemName(settings.Region);
            }

            return new AmazonS3Client(new BasicAWSCredentials(settings.AccessKey, settings.SecretKey), config);
        });
        services.Configure<AzureBlobOptions>(configuration.GetSection("Storage"));
        services.AddSingleton<IMediaStorage>(provider =>
        {
            var providerName = provider.GetRequiredService<IConfiguration>()["Storage:Provider"];
            if (string.Equals(providerName, "AzureBlob", StringComparison.OrdinalIgnoreCase))
            {
                return AzureBlobStorageFactory.Create(provider);
            }

            return ActivatorUtilities.CreateInstance<S3MediaStorage>(provider);
        });
        return services;
    }
}
