using Azure.Storage.Blobs;
using Azure.Storage.Blobs.Models;
using Framily.Api.Shared.Storage;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Testcontainers.Azurite;

namespace Framily.Api.Tests;

public sealed class AzureBlobMediaStorageTests
{
    private static readonly Uri AccountUri = new("https://stframilytest.blob.core.windows.net/");

    private static AzureBlobMediaStorage CreateOffline(int[]? keyFetches = null)
    {
        var fetches = keyFetches ?? new int[1];
        return new AzureBlobMediaStorage(
            new BlobServiceClient(AccountUri),
            "media",
            Options.Create(new StorageOptions()),
            TimeProvider.System,
            (start, expiry, _) =>
            {
                fetches[0]++;
                return Task.FromResult(BlobsModelFactory.UserDelegationKey(
                    "oid", "tid", start, expiry, "b", "2023-11-03", Convert.ToBase64String(new byte[32])));
            });
    }

    private static IMediaStorage Resolve(Dictionary<string, string?> settings)
    {
        var configuration = new ConfigurationBuilder().AddInMemoryCollection(settings).Build();
        var services = new ServiceCollection();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton(TimeProvider.System);
        services.AddFramilyStorage(configuration);
        return services.BuildServiceProvider().GetRequiredService<IMediaStorage>();
    }

    [Fact]
    public void Provider_defaults_to_s3() =>
        Assert.IsType<S3MediaStorage>(Resolve(new() { ["Storage:ServiceUrl"] = "http://localhost:9000", ["Storage:AccessKey"] = "a", ["Storage:SecretKey"] = "b" }));

    [Fact]
    public void Provider_azure_blob_selects_the_azure_adapter() =>
        Assert.IsType<AzureBlobMediaStorage>(Resolve(new()
        {
            ["Storage:Provider"] = "AzureBlob",
            ["Storage:BlobServiceUri"] = AccountUri.ToString(),
        }));

    [Fact]
    public void Azure_blob_requires_a_service_uri() =>
        Assert.Throws<InvalidOperationException>(() => Resolve(new() { ["Storage:Provider"] = "AzureBlob" }));

    [Fact]
    public void Upload_url_is_a_write_only_user_delegation_sas_with_blob_type_header()
    {
        var upload = CreateOffline().CreateUploadUrl("spaces/1/2/abc", "image/jpeg", 2048, TimeSpan.FromMinutes(10));

        Assert.Equal("/media/spaces/1/2/abc", upload.Url.AbsolutePath);
        var query = System.Web.HttpUtility.ParseQueryString(upload.Url.Query);
        Assert.Equal("cw", query["sp"]);
        Assert.Equal("b", query["sr"]);
        Assert.Equal("https", query["spr"]);
        Assert.False(string.IsNullOrEmpty(query["sig"]));
        Assert.Equal("oid", query["skoid"]);
        Assert.Equal("BlockBlob", upload.Headers!["x-ms-blob-type"]);
        Assert.True(upload.ExpiresAt > DateTimeOffset.UtcNow.AddMinutes(9));
    }

    [Fact]
    public void Download_url_is_a_read_only_sas()
    {
        var url = CreateOffline().CreateDownloadUrl("spaces/1/2/abc", TimeSpan.FromMinutes(15));

        var query = System.Web.HttpUtility.ParseQueryString(url.Query);
        Assert.Equal("r", query["sp"]);
        Assert.False(string.IsNullOrEmpty(query["sig"]));
    }

    [Fact]
    public void User_delegation_key_is_cached_between_calls()
    {
        var fetches = new int[1];
        var storage = CreateOffline(fetches);

        storage.CreateDownloadUrl("a", TimeSpan.FromMinutes(15));
        storage.CreateUploadUrl("b", "image/png", 10, TimeSpan.FromMinutes(10));

        Assert.Equal(1, fetches[0]);
    }

    [Fact]
    public void Upload_validates_media_rules()
    {
        var storage = CreateOffline();

        Assert.Throws<ArgumentException>(() => storage.CreateUploadUrl("a", "text/html", 10, TimeSpan.FromMinutes(1)));
        Assert.Throws<ArgumentOutOfRangeException>(() => storage.CreateUploadUrl("a", "image/png", 0, TimeSpan.FromMinutes(1)));
    }
}

public sealed class AzureBlobMediaStorageAzuriteTests : IAsyncLifetime
{
    private readonly AzuriteContainer azurite = new AzuriteBuilder("mcr.microsoft.com/azure-storage/azurite:3.35.0")
        .WithCommand("--skipApiVersionCheck")
        .Build();

    public Task InitializeAsync() => azurite.StartAsync();

    public Task DisposeAsync() => azurite.DisposeAsync().AsTask();

    private AzureBlobMediaStorage CreateStorage(out BlobContainerClient container)
    {
        var service = new BlobServiceClient(azurite.GetConnectionString());
        container = service.GetBlobContainerClient("media");
        return new AzureBlobMediaStorage(service, "media", Options.Create(new StorageOptions()), TimeProvider.System);
    }

    [Fact]
    public async Task Ensure_ready_creates_a_private_container_and_exists_and_delete_work()
    {
        var storage = CreateStorage(out var container);

        await storage.EnsureReadyAsync(CancellationToken.None);
        await storage.EnsureReadyAsync(CancellationToken.None);
        var properties = await container.GetPropertiesAsync();
        Assert.Equal(PublicAccessType.None, properties.Value.PublicAccess ?? PublicAccessType.None);

        Assert.False(await storage.ExistsAsync("spaces/1/2/x", CancellationToken.None));
        await container.GetBlobClient("spaces/1/2/x").UploadAsync(new BinaryData("hello"));
        Assert.True(await storage.ExistsAsync("spaces/1/2/x", CancellationToken.None));

        await storage.DeleteAsync("spaces/1/2/x", CancellationToken.None);
        await storage.DeleteAsync("spaces/1/2/x", CancellationToken.None);
        Assert.False(await storage.ExistsAsync("spaces/1/2/x", CancellationToken.None));
    }
}
