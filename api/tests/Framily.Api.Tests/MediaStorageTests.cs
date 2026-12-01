using Amazon.Runtime;
using Amazon.S3;
using Framily.Api.Shared.Storage;
using Microsoft.Extensions.Options;

namespace Framily.Api.Tests;

public sealed class MediaStorageTests
{
    private static readonly StorageOptions Settings = new()
    {
        ServiceUrl = "http://localhost:9000",
        Bucket = "media",
        AccessKey = "key",
        SecretKey = "secret",
    };

    private static S3MediaStorage CreateStorage()
    {
        var s3 = new AmazonS3Client(
            new BasicAWSCredentials(Settings.AccessKey, Settings.SecretKey),
            new AmazonS3Config { ServiceURL = Settings.ServiceUrl, ForcePathStyle = true });
        return new S3MediaStorage(s3, Options.Create(Settings), TimeProvider.System);
    }

    [Theory]
    [InlineData("image/jpeg", 1024)]
    [InlineData("video/mp4", 100_000_000)]
    public void Allowed_types_within_limits_pass(string contentType, long size) =>
        MediaRules.Validate(Settings, contentType, size);

    [Theory]
    [InlineData("application/x-msdownload")]
    [InlineData("text/html")]
    public void Disallowed_types_are_rejected(string contentType) =>
        Assert.Throws<ArgumentException>(() => MediaRules.Validate(Settings, contentType, 10));

    [Theory]
    [InlineData("image/png", 0)]
    [InlineData("image/png", 16 * 1024 * 1024)]
    public void Sizes_outside_limits_are_rejected(string contentType, long size) =>
        Assert.Throws<ArgumentOutOfRangeException>(() => MediaRules.Validate(Settings, contentType, size));

    [Fact]
    public void Upload_url_is_presigned_and_expires()
    {
        var upload = CreateStorage().CreateUploadUrl("spaces/1/a.jpg", "image/jpeg", 2048, TimeSpan.FromMinutes(5));

        Assert.Contains("X-Amz-Signature", upload.Url.Query);
        Assert.Contains("/media/spaces/1/a.jpg", upload.Url.AbsolutePath);
    }

    private static S3MediaStorage CreateStorage(string? serviceUrl, string? region = null)
    {
        var options = new StorageOptions { ServiceUrl = serviceUrl, Region = region ?? "eu-west-1", Bucket = "media", AccessKey = "key", SecretKey = "secret" };
        var config = new AmazonS3Config { ForcePathStyle = true };
        if (serviceUrl is null)
        {
            config.RegionEndpoint = Amazon.RegionEndpoint.GetBySystemName(options.Region);
        }
        else
        {
            config.ServiceURL = serviceUrl;
        }

        var s3 = new AmazonS3Client(new BasicAWSCredentials("key", "secret"), config);
        return new S3MediaStorage(s3, Options.Create(options), TimeProvider.System);
    }

    [Theory]
    [InlineData("http://localhost:9000", "http")]
    [InlineData("https://s3.example.test", "https")]
    [InlineData(null, "https")]
    public void Presigned_urls_follow_the_scheme_of_the_configured_service_url(string? serviceUrl, string scheme)
    {
        var storage = CreateStorage(serviceUrl);

        Assert.Equal(scheme, storage.CreateDownloadUrl("a.jpg", TimeSpan.FromMinutes(5)).Scheme);
        Assert.Equal(scheme, storage.CreateUploadUrl("a.jpg", "image/jpeg", 100, TimeSpan.FromMinutes(5)).Url.Scheme);
    }

    [Theory]
    [InlineData(15, 15)]
    [InlineData(0, 1)]
    [InlineData(-5, 1)]
    [InlineData(1, 1)]
    [InlineData(60, 60)]
    [InlineData(61, 60)]
    [InlineData(100000, 60)]
    public void Download_url_lifetime_is_clamped_to_one_through_sixty_minutes(int configured, int expectedMinutes) =>
        Assert.Equal(TimeSpan.FromMinutes(expectedMinutes), new StorageOptions { DownloadUrlMinutes = configured }.DownloadUrlLifetime);

    [Fact]
    public void Download_url_lifetime_defaults_to_fifteen_minutes() =>
        Assert.Equal(TimeSpan.FromMinutes(15), new StorageOptions().DownloadUrlLifetime);

    [Fact]
    public void Download_url_is_presigned_never_public()
    {
        var url = CreateStorage().CreateDownloadUrl("spaces/1/a.jpg", TimeSpan.FromMinutes(5));

        Assert.Contains("X-Amz-Signature", url.Query);
    }
}
