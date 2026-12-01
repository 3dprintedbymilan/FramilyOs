using System.Text.RegularExpressions;

namespace Framily.Api.Tests;

public sealed class DownloadUrlLifetimeTests : EventsTestBase
{
    protected override Dictionary<string, string?> Settings => new() { ["Storage:DownloadUrlMinutes"] = "5" };

    [Fact]
    public async Task Event_cover_download_urls_use_the_configured_lifetime()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var key = await Cover(owner, spaceId);

        var created = await CreateEvent(owner, spaceId, EventBody(coverImageKey: key));

        var url = created.GetProperty("coverImageUrl").GetString()!;
        Assert.Equal("300", Regex.Match(url, @"ttl=(\d+)").Groups[1].Value);
    }
}

public sealed class DownloadUrlLifetimeDefaultTests : EventsTestBase
{
    [Fact]
    public async Task Event_cover_download_urls_default_to_fifteen_minutes()
    {
        var owner = await NewUser();
        var spaceId = await CreateSpace(owner);
        var key = await Cover(owner, spaceId);

        var created = await CreateEvent(owner, spaceId, EventBody(coverImageKey: key));

        Assert.Contains("ttl=900", created.GetProperty("coverImageUrl").GetString());
    }
}
