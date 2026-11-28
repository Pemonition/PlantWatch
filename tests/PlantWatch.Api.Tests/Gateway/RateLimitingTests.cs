using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Mvc;
using PlantWatch.Api.Tests.Infrastructure;

namespace PlantWatch.Api.Tests.Gateway;

/// <summary>
/// The gateway's two limiters under concurrent load: the per-client token bucket on <c>/api</c>
/// and the per-IP fixed window on everything proxied.
/// </summary>
public sealed class RateLimitingTests : IAsyncLifetime
{
    private EchoDownstream _downstream = null!;
    private readonly List<GatewayFactory> _gateways = [];

    public async Task InitializeAsync() => _downstream = await EchoDownstream.StartAsync();

    public async Task DisposeAsync()
    {
        foreach (GatewayFactory gateway in _gateways)
        {
            await gateway.DisposeAsync();
        }

        await _downstream.DisposeAsync();
    }

    [Fact]
    public async Task Token_bucket_admits_the_burst_and_rejects_the_rest_with_429()
    {
        // Bucket of 5 that effectively never refills during the test.
        HttpClient client = CreateGateway(tokenLimit: 5, replenishment: TimeSpan.FromHours(1));

        HttpResponseMessage[] responses = await SendConcurrentlyAsync(client, "/api/machines", count: 50, clientId: "dashboard");

        Assert.Equal(5, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
        Assert.Equal(45, responses.Count(r => r.StatusCode == HttpStatusCode.TooManyRequests));
        Assert.Equal(5, _downstream.RequestCount);

        HttpResponseMessage rejected = responses.First(r => r.StatusCode == HttpStatusCode.TooManyRequests);
        Assert.True(rejected.Headers.RetryAfter?.Delta > TimeSpan.Zero, "429 must say when to retry.");
        Assert.Equal("application/problem+json", rejected.Content.Headers.ContentType?.MediaType);
        ProblemDetails? problem = await rejected.Content.ReadFromJsonAsync<ProblemDetails>();
        Assert.Equal(429, problem?.Status);
    }

    [Fact]
    public async Task Token_bucket_refills_over_time()
    {
        HttpClient client = CreateGateway(tokenLimit: 1, tokensPerPeriod: 1, replenishment: TimeSpan.FromMilliseconds(200));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/machines", "c1")).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await GetAsync(client, "/api/machines", "c1")).StatusCode);

        await Task.Delay(TimeSpan.FromMilliseconds(600));

        Assert.Equal(HttpStatusCode.OK, (await GetAsync(client, "/api/machines", "c1")).StatusCode);
    }

    [Fact]
    public async Task Each_client_has_its_own_bucket()
    {
        HttpClient client = CreateGateway(tokenLimit: 2, replenishment: TimeSpan.FromHours(1));

        await SendConcurrentlyAsync(client, "/api/machines", count: 10, clientId: "noisy-client");
        HttpResponseMessage other = await GetAsync(client, "/api/machines", "quiet-client");

        Assert.Equal(HttpStatusCode.OK, other.StatusCode);
    }

    [Fact]
    public async Task Fixed_window_per_address_cannot_be_dodged_by_rotating_client_ids()
    {
        HttpClient client = CreateGateway(tokenLimit: 1000, ipPermitLimit: 3);

        List<HttpStatusCode> statuses = [];
        for (int i = 0; i < 5; i++)
        {
            statuses.Add((await GetAsync(client, "/api/machines", $"client-{i}")).StatusCode);
        }

        Assert.Equal(
            [HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.OK, HttpStatusCode.TooManyRequests, HttpStatusCode.TooManyRequests],
            statuses);
    }

    [Fact]
    public async Task Hub_route_is_not_subject_to_the_api_token_bucket()
    {
        HttpClient client = CreateGateway(tokenLimit: 1, replenishment: TimeSpan.FromHours(1));

        HttpResponseMessage[] responses = await SendConcurrentlyAsync(client, "/hubs/telemetry/negotiate", count: 5, clientId: "dashboard");

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    [Fact]
    public async Task Health_probes_are_never_rate_limited()
    {
        HttpClient client = CreateGateway(tokenLimit: 1, ipPermitLimit: 1);

        HttpResponseMessage[] live = await SendConcurrentlyAsync(client, "/health/live", count: 10, clientId: null);
        HttpResponseMessage[] ready = await SendConcurrentlyAsync(client, "/health", count: 10, clientId: null);

        Assert.All(live.Concat(ready), r => Assert.Equal(HttpStatusCode.OK, r.StatusCode));
    }

    private HttpClient CreateGateway(
        int tokenLimit,
        int tokensPerPeriod = 1,
        TimeSpan? replenishment = null,
        int ipPermitLimit = 10_000)
    {
        GatewayFactory gateway = new(_downstream.CreateHandler, new Dictionary<string, string?>
        {
            ["RateLimiting:PerClientTokenBucket:TokenLimit"] = tokenLimit.ToString(),
            ["RateLimiting:PerClientTokenBucket:TokensPerPeriod"] = tokensPerPeriod.ToString(),
            ["RateLimiting:PerClientTokenBucket:ReplenishmentPeriod"] = (replenishment ?? TimeSpan.FromHours(1)).ToString("c"),
            ["RateLimiting:PerIpFixedWindow:PermitLimit"] = ipPermitLimit.ToString(),
            ["RateLimiting:PerIpFixedWindow:Window"] = TimeSpan.FromHours(1).ToString("c"),
        });
        _gateways.Add(gateway);
        return gateway.CreateClient();
    }

    private static Task<HttpResponseMessage[]> SendConcurrentlyAsync(HttpClient client, string path, int count, string? clientId) =>
        Task.WhenAll(Enumerable.Range(0, count).Select(_ => GetAsync(client, path, clientId)));

    private static Task<HttpResponseMessage> GetAsync(HttpClient client, string path, string? clientId)
    {
        HttpRequestMessage request = new(path.Contains("negotiate") ? HttpMethod.Post : HttpMethod.Get, path);
        if (clientId is not null)
        {
            request.Headers.Add("X-Client-Id", clientId);
        }

        return client.SendAsync(request);
    }
}
