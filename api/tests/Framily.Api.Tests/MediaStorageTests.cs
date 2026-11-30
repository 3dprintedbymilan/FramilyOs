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

    [Fact]
    public void Download_url_is_presigned_never_public()
    {
        var url = CreateStorage().CreateDownloadUrl("spaces/1/a.jpg", TimeSpan.FromMinutes(5));

        Assert.Contains("X-Amz-Signature", url.Query);
    }
}
