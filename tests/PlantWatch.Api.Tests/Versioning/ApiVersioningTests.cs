using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using PlantWatch.Api.Contracts;
using PlantWatch.Api.Tests.Infrastructure;
using PlantWatch.Application.Dtos;

namespace PlantWatch.Api.Tests.Versioning;

/// <summary>How a request selects an API version, and what each version returns.</summary>
public sealed class ApiVersioningTests : IClassFixture<ApiFactory>
{
    private readonly HttpClient _client;

    public ApiVersioningTests(ApiFactory factory) => _client = factory.CreateAuthenticatedClient();

    [Fact]
    public async Task Unversioned_request_is_served_as_v1_so_existing_clients_keep_working()
    {
        using HttpResponseMessage response = await _client.GetAsync("/api/machines");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        List<MachineDto>? machines = await response.Content.ReadFromJsonAsync<List<MachineDto>>();
        Assert.Equal(["PRESS-01", "LATHE-02"], machines!.Select(m => m.Code));
    }

    [Fact]
    public async Task Url_segment_selects_v1()
    {
        List<MachineDto>? machines = await _client.GetFromJsonAsync<List<MachineDto>>("/api/v1/machines");

        Assert.Equal(2, machines?.Count);
    }

    [Fact]
    public async Task Url_segment_selects_v2()
    {
        MachineListResponse? body = await _client.GetFromJsonAsync<MachineListResponse>("/api/v2/machines");

        Assert.Equal(2, body?.Count);
        Assert.Equal(["PRESS-01", "LATHE-02"], body!.Items.Select(m => m.Code));
    }

    [Fact]
    public async Task Header_selects_v2_on_the_unversioned_path()
    {
        using HttpRequestMessage request = new(HttpMethod.Get, "/api/machines");
        request.Headers.Add(ApiVersions.HeaderName, "2.0");

        using HttpResponseMessage response = await _client.SendAsync(request);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Object, await RootKindAsync(response));
    }

    [Fact]
    public async Task Query_string_selects_v2_on_the_unversioned_path()
    {
        using HttpResponseMessage response = await _client.GetAsync("/api/machines?api-version=2.0");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Object, await RootKindAsync(response));
    }

    [Fact]
    public async Task Responses_report_supported_and_deprecated_versions()
    {
        using HttpResponseMessage response = await _client.GetAsync("/api/v2/machines");

        Assert.Equal("2.0", string.Join(",", response.Headers.GetValues("api-supported-versions")));
        Assert.Equal("1.0", string.Join(",", response.Headers.GetValues("api-deprecated-versions")));
    }

    [Fact]
    public async Task Unsupported_version_in_the_path_is_an_unknown_resource()
    {
        // In the URL the version is part of the resource's address: no such address, 404.
        using HttpResponseMessage response = await _client.GetAsync("/api/v3/machines");

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/machines?api-version=3.0")]
    [InlineData("/api/machines?api-version=banana")]
    public async Task Unsupported_version_in_the_query_is_a_bad_request(string path)
    {
        using HttpResponseMessage response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Theory]
    [InlineData("/api/v1/machines/PRESS-01/readings")]
    [InlineData("/api/v2/machines/PRESS-01/readings")]
    [InlineData("/api/machines/PRESS-01/readings")]
    public async Task Unchanged_endpoints_are_served_by_every_version(string path)
    {
        using HttpResponseMessage response = await _client.GetAsync(path);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Theory]
    [InlineData("v1", "/api/v1/machines")]
    [InlineData("v2", "/api/v2/machines")]
    public async Task Each_version_has_its_own_openapi_document(string document, string expectedPath)
    {
        string json = await _client.GetStringAsync($"/swagger/{document}/swagger.json");

        using JsonDocument openApi = JsonDocument.Parse(json);
        Assert.True(openApi.RootElement.GetProperty("paths").TryGetProperty(expectedPath, out _),
            $"{document} document should list {expectedPath}.");
    }

    private static async Task<JsonValueKind> RootKindAsync(HttpResponseMessage response)
    {
        using JsonDocument body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.ValueKind;
    }
}
