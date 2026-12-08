using System.Net;
using System.Net.Http.Json;
using PlantWatch.Api.Contracts;
using PlantWatch.Api.Tests.Infrastructure;
using PlantWatch.Application.Dtos;

namespace PlantWatch.Api.Tests.Gateway;

/// <summary>
/// End to end in memory: client → gateway (rate limiter, YARP) → the real API host. Proves that
/// version selection survives the hop and that the API's version headers reach the client.
/// </summary>
public sealed class GatewayToApiTests : IClassFixture<ApiFactory>, IAsyncLifetime
{
    private readonly ApiFactory _api;
    private GatewayFactory _gateway = null!;
    private HttpClient _client = null!;

    public GatewayToApiTests(ApiFactory api) => _api = api;

    public Task InitializeAsync()
    {
        _gateway = new GatewayFactory(() => _api.Server.CreateHandler());
        _client = _gateway.CreateClient();
        _client.DefaultRequestHeaders.Authorization =
            new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", _api.CreateAccessToken("operator"));
        return Task.CompletedTask;
    }

    public async Task DisposeAsync()
    {
        _client.Dispose();
        await _gateway.DisposeAsync();
    }

    [Fact]
    public async Task V1_through_the_gateway_returns_the_bare_array()
    {
        List<MachineDto>? machines = await _client.GetFromJsonAsync<List<MachineDto>>("/api/machines");

        Assert.Equal(2, machines?.Count);
    }

    [Fact]
    public async Task V2_path_through_the_gateway_returns_the_envelope()
    {
        using HttpResponseMessage response = await _client.GetAsync("/api/v2/machines");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        MachineListResponse? body = await response.Content.ReadFromJsonAsync<MachineListResponse>();
        Assert.Equal(2, body?.Count);
        Assert.Equal("1.0", string.Join(",", response.Headers.GetValues("api-deprecated-versions")));
    }

    [Fact]
    public async Task Version_header_through_the_gateway_selects_v2()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/machines");
        request.Headers.Add(ApiVersions.HeaderName, "2.0");

        using HttpResponseMessage response = await _client.SendAsync(request);
        MachineListResponse? body = await response.Content.ReadFromJsonAsync<MachineListResponse>();

        Assert.Equal(2, body?.Count);
    }

    [Fact]
    public async Task Api_health_is_reachable_through_the_gateway()
    {
        using HttpResponseMessage response = await _client.GetAsync("/health/api");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }
}
