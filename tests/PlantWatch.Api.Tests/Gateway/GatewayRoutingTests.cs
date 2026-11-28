using System.Net;
using System.Net.Http.Json;
using PlantWatch.Api.Tests.Infrastructure;

namespace PlantWatch.Api.Tests.Gateway;

/// <summary>Routes, transforms and health of the YARP gateway, against an echo downstream.</summary>
public sealed class GatewayRoutingTests : IAsyncLifetime
{
    private EchoDownstream _downstream = null!;
    private GatewayFactory _gateway = null!;
    private HttpClient _client = null!;

    public async Task InitializeAsync()
    {
        _downstream = await EchoDownstream.StartAsync();
        _gateway = new GatewayFactory(_downstream.CreateHandler);
        _client = _gateway.CreateClient();
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _gateway.DisposeAsync();
        await _downstream.DisposeAsync();
    }

    [Fact]
    public async Task Api_route_forwards_path_and_query_unchanged()
    {
        EchoResponse? echo = await _client.GetFromJsonAsync<EchoResponse>("/api/machines/PRESS-01/readings?take=5");

        Assert.NotNull(echo);
        Assert.Equal("GET", echo.Method);
        Assert.Equal("/api/machines/PRESS-01/readings", echo.Path);
        Assert.Equal("?take=5", echo.Query);
    }

    [Fact]
    public async Task Api_route_forwards_versioned_paths_and_the_version_header()
    {
        EchoResponse? byPath = await _client.GetFromJsonAsync<EchoResponse>("/api/v2/machines");

        using HttpRequestMessage request = new(HttpMethod.Get, "/api/machines");
        request.Headers.Add("X-Api-Version", "2.0");
        using HttpResponseMessage response = await _client.SendAsync(request);
        EchoResponse? byHeader = await response.Content.ReadFromJsonAsync<EchoResponse>();

        Assert.Equal("/api/v2/machines", byPath?.Path);
        Assert.Equal("2.0", byHeader?.ApiVersion);
    }

    [Fact]
    public async Task Gateway_adds_forwarded_headers()
    {
        EchoResponse? echo = await _client.GetFromJsonAsync<EchoResponse>("/api/machines");

        Assert.Equal("localhost", echo?.ForwardedHost);
    }

    [Fact]
    public async Task Hub_route_forwards_signalr_negotiation()
    {
        using HttpResponseMessage response = await _client.PostAsync("/hubs/telemetry/negotiate?negotiateVersion=1", null);
        EchoResponse? echo = await response.Content.ReadFromJsonAsync<EchoResponse>();

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("POST", echo?.Method);
        Assert.Equal("/hubs/telemetry/negotiate", echo?.Path);
    }

    [Fact]
    public async Task Api_health_route_rewrites_to_the_api_health_endpoint()
    {
        // The echo answers "Healthy" only on /health; any other path would get an echo body.
        string body = await _client.GetStringAsync("/health/api");

        Assert.Equal("Healthy", body);
    }

    [Fact]
    public async Task Unmatched_paths_are_not_forwarded()
    {
        using HttpResponseMessage response = await _client.GetAsync("/admin/secrets");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        Assert.Equal(0, _downstream.RequestCount);
    }

    [Fact]
    public async Task Liveness_is_answered_by_the_gateway_itself()
    {
        using HttpResponseMessage response = await _client.GetAsync("/health/live");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(0, _downstream.RequestCount);
    }

    [Fact]
    public async Task Readiness_follows_the_api_health_probed_by_yarp()
    {
        // Active probing on, fast, and one failure is enough to take the destination out.
        await using GatewayFactory gateway = new(_downstream.CreateHandler, new Dictionary<string, string?>
        {
            ["ReverseProxy:Clusters:plantwatch-api:HealthCheck:Active:Enabled"] = "true",
            ["ReverseProxy:Clusters:plantwatch-api:HealthCheck:Active:Interval"] = "00:00:00.100",
            ["ReverseProxy:Clusters:plantwatch-api:Metadata:ConsecutiveFailuresHealthPolicy.Threshold"] = "1",
        });
        HttpClient client = gateway.CreateClient();

        Assert.Equal(HttpStatusCode.OK, await WaitForStatusAsync(client, "/health", HttpStatusCode.OK));

        _downstream.Healthy = false;

        Assert.Equal(HttpStatusCode.ServiceUnavailable, await WaitForStatusAsync(client, "/health", HttpStatusCode.ServiceUnavailable));
        using HttpResponseMessage proxied = await client.GetAsync("/api/machines");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, proxied.StatusCode);

        _downstream.Healthy = true;

        Assert.Equal(HttpStatusCode.OK, await WaitForStatusAsync(client, "/health", HttpStatusCode.OK));
    }

    /// <summary>Polls until the expected status or a timeout; returns the last status seen.</summary>
    private static async Task<HttpStatusCode> WaitForStatusAsync(HttpClient client, string path, HttpStatusCode expected)
    {
        HttpStatusCode last = default;
        DateTime deadline = DateTime.UtcNow.AddSeconds(10);

        while (DateTime.UtcNow < deadline)
        {
            using HttpResponseMessage response = await client.GetAsync(path);
            last = response.StatusCode;
            if (last == expected)
            {
                break;
            }

            await Task.Delay(50);
        }

        return last;
    }
}
