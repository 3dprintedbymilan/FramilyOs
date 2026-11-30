using System.Net;
using System.Net.Http.Json;

namespace Framily.Api.Tests;

public sealed class HttpPipelineTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient client;

    public HttpPipelineTests(ApiFactory factory) => client = factory.CreateClient();

    [Fact]
    public async Task Liveness_endpoint_returns_ok_without_database()
    {
        var response = await client.GetAsync("/health");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Unknown_route_returns_problem_details()
    {
        var response = await client.GetAsync("/api/does-not-exist");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
    }

    [Fact]
    public async Task Response_echoes_a_correlation_id()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/health");
        request.Headers.Add("X-Correlation-Id", "abc123");

        var response = await client.SendAsync(request);

        Assert.Equal("abc123", response.Headers.GetValues("X-Correlation-Id").Single());
    }

    [Fact]
    public async Task Correlation_id_is_generated_when_missing()
    {
        var response = await client.GetAsync("/health");

        Assert.False(string.IsNullOrWhiteSpace(response.Headers.GetValues("X-Correlation-Id").Single()));
    }

    [Fact]
    public async Task Modules_are_listed()
    {
        var modules = await client.GetFromJsonAsync<string[]>("/api/modules");

        Assert.Contains("Spaces", modules!);
        Assert.Contains("Memories", modules!);
    }
}
