using System.Collections.Concurrent;
using Framily.Api.Shared.Storage;

namespace Framily.Api.Tests;

public sealed class FakeMediaStorage : IMediaStorage
{
    private readonly ConcurrentDictionary<string, byte> objects = new();

    public IReadOnlyCollection<string> Keys => objects.Keys.ToList();

    public void Put(string key) => objects[key] = 0;

    public bool Contains(string key) => objects.ContainsKey(key);

    public Task EnsureReadyAsync(CancellationToken cancellationToken) => Task.CompletedTask;

    public PresignedUpload CreateUploadUrl(string key, string contentType, long sizeBytes, TimeSpan lifetime)
    {
        MediaRules.Validate(new StorageOptions(), contentType, sizeBytes);
        return new PresignedUpload(
            new Uri($"https://storage.test/upload/{key}"), key, contentType, DateTimeOffset.UtcNow.Add(lifetime),
            new Dictionary<string, string> { ["x-test"] = "1" });
    }

    public Uri CreateDownloadUrl(string key, TimeSpan lifetime) => new($"https://storage.test/download/{key}?ttl={(int)lifetime.TotalSeconds}");

    public Task DeleteAsync(string key, CancellationToken cancellationToken)
    {
        objects.TryRemove(key, out _);
        return Task.CompletedTask;
    }

    public Task<bool> ExistsAsync(string key, CancellationToken cancellationToken) => Task.FromResult(objects.ContainsKey(key));
}
