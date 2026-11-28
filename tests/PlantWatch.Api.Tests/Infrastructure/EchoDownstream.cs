using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.TestHost;

namespace PlantWatch.Api.Tests.Infrastructure;

/// <summary>
/// A stand-in for the API that answers every request with what it received, so gateway tests
/// can assert exactly what was forwarded: path, query, version header, forwarded headers.
/// </summary>
public sealed class EchoDownstream : IAsyncDisposable
{
    private readonly WebApplication _app;

    private EchoDownstream(WebApplication app) => _app = app;

    /// <summary>Number of requests that reached the downstream.</summary>
    public int RequestCount => _count;

    private int _count;

    /// <summary>When false, <c>/health</c> answers 503, as the API does when it is unhealthy.</summary>
    public bool Healthy { get; set; } = true;

    /// <summary>Starts the echo host.</summary>
    public static async Task<EchoDownstream> StartAsync()
    {
        WebApplicationBuilder builder = WebApplication.CreateBuilder();
        builder.WebHost.UseTestServer();
        WebApplication app = builder.Build();

        EchoDownstream echo = new(app);

        app.MapGet("/health", () => echo.Healthy ? Results.Text("Healthy") : Results.StatusCode(StatusCodes.Status503ServiceUnavailable));

        app.Map("/{**path}", (HttpContext context) =>
        {
            Interlocked.Increment(ref echo._count);
            return Results.Ok(new EchoResponse(
                context.Request.Method,
                context.Request.Path.Value ?? string.Empty,
                context.Request.QueryString.Value ?? string.Empty,
                context.Request.Headers["X-Api-Version"].ToString(),
                context.Request.Headers["X-Forwarded-For"].ToString(),
                context.Request.Headers["X-Forwarded-Host"].ToString(),
                context.Request.Headers["X-Client-Id"].ToString()));
        });

        await app.StartAsync();
        return echo;
    }

    /// <summary>Creates a handler that reaches this host in memory.</summary>
    public HttpMessageHandler CreateHandler() => _app.GetTestServer().CreateHandler();

    /// <inheritdoc />
    public async ValueTask DisposeAsync() => await _app.DisposeAsync();
}

/// <summary>What <see cref="EchoDownstream"/> saw.</summary>
public sealed record EchoResponse(
    string Method,
    string Path,
    string Query,
    string ApiVersion,
    string ForwardedFor,
    string ForwardedHost,
    string ClientId);
