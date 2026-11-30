using Azure;
using Azure.Identity;
using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Azure.Storage.Blobs.Specialized;
using Azure.Storage.Sas;
using Microsoft.Extensions.Options;

namespace Framily.Api.Shared.Storage;

public sealed class AzureBlobOptions
{
    public string? BlobServiceUri { get; set; }
    public string Container { get; set; } = "media";
}

public delegate Task<UserDelegationKey> UserDelegationKeyFetcher(DateTimeOffset startsOn, DateTimeOffset expiresOn, CancellationToken cancellationToken);

public sealed class AzureBlobMediaStorage : IMediaStorage
{
    public const string BlobTypeHeader = "x-ms-blob-type";
    public const string BlockBlobType = "BlockBlob";

    private static readonly TimeSpan KeyValidity = TimeSpan.FromHours(24);
    private static readonly TimeSpan KeyClockSkew = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan KeyRefreshMargin = TimeSpan.FromMinutes(30);

    private readonly BlobContainerClient container;
    private readonly StorageOptions limits;
    private readonly TimeProvider clock;
    private readonly UserDelegationKeyFetcher fetchKey;
    private readonly object keyLock = new();
    private UserDelegationKey? cachedKey;

    public AzureBlobMediaStorage(
        BlobServiceClient service,
        string containerName,
        IOptions<StorageOptions> limits,
        TimeProvider clock,
        UserDelegationKeyFetcher? keyFetcher = null)
    {
        container = service.GetBlobContainerClient(containerName);
        this.limits = limits.Value;
        this.clock = clock;
        fetchKey = keyFetcher ?? (async (start, expiry, token) =>
            (await service.GetUserDelegationKeyAsync(start, expiry, token)).Value);
    }

    public async Task EnsureReadyAsync(CancellationToken cancellationToken) =>
        await container.CreateIfNotExistsAsync(PublicAccessType.None, cancellationToken: cancellationToken);

    public PresignedUpload CreateUploadUrl(string key, string contentType, long sizeBytes, TimeSpan lifetime)
    {
        MediaRules.Validate(limits, contentType, sizeBytes);
        var expires = clock.GetUtcNow().Add(lifetime);
        var url = Sign(key, BlobSasPermissions.Create | BlobSasPermissions.Write, expires);
        var headers = new Dictionary<string, string> { [BlobTypeHeader] = BlockBlobType };
        return new PresignedUpload(url, key, contentType, expires, headers);
    }

    public Uri CreateDownloadUrl(string key, TimeSpan lifetime) =>
        Sign(key, BlobSasPermissions.Read, clock.GetUtcNow().Add(lifetime));

    public async Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) =>
        (await container.GetBlobClient(key).ExistsAsync(cancellationToken)).Value;

    public async Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        try
        {
            await container.GetBlobClient(key).DeleteIfExistsAsync(cancellationToken: cancellationToken);
        }
        catch (RequestFailedException exception) when (exception.Status == 404)
        {
        }
    }

    private Uri Sign(string key, BlobSasPermissions permissions, DateTimeOffset expires)
    {
        var blob = container.GetBlobClient(key);
        var builder = new BlobSasBuilder(permissions, expires)
        {
            BlobContainerName = container.Name,
            BlobName = key,
            Resource = "b",
            StartsOn = clock.GetUtcNow().Subtract(KeyClockSkew),
            Protocol = SasProtocol.Https,
        };
        return blob.GenerateUserDelegationSasUri(builder, GetKey(expires));
    }

    private UserDelegationKey GetKey(DateTimeOffset neededUntil)
    {
        lock (keyLock)
        {
            var now = clock.GetUtcNow();
            if (cachedKey is { } current && current.SignedExpiresOn > neededUntil.Add(KeyRefreshMargin))
            {
                return current;
            }

            var expiresOn = now.Add(KeyValidity);
            if (neededUntil.Add(KeyRefreshMargin) > expiresOn)
            {
                expiresOn = neededUntil.Add(KeyRefreshMargin);
            }

            cachedKey = fetchKey(now.Subtract(KeyClockSkew), expiresOn, CancellationToken.None).GetAwaiter().GetResult();
            return cachedKey;
        }
    }
}

public static class AzureBlobStorageFactory
{
    public static AzureBlobMediaStorage Create(IServiceProvider provider)
    {
        var settings = provider.GetRequiredService<IOptions<AzureBlobOptions>>().Value;
        if (string.IsNullOrWhiteSpace(settings.BlobServiceUri))
        {
            throw new InvalidOperationException("Storage:BlobServiceUri is required when Storage:Provider is AzureBlob.");
        }

        var credential = new DefaultAzureCredential(new DefaultAzureCredentialOptions
        {
            ManagedIdentityClientId = Environment.GetEnvironmentVariable("AZURE_CLIENT_ID"),
        });
        var service = new BlobServiceClient(new Uri(settings.BlobServiceUri), credential);
        return new AzureBlobMediaStorage(
            service,
            string.IsNullOrWhiteSpace(settings.Container) ? "media" : settings.Container,
            provider.GetRequiredService<IOptions<StorageOptions>>(),
            provider.GetRequiredService<TimeProvider>());
    }
}
