using Microsoft.AspNetCore.HttpOverrides;
using PlantWatch.Gateway.Health;
using PlantWatch.Gateway.RateLimiting;

// PlantWatch API gateway: a YARP reverse proxy that is the single HTTP entry point to the API.
// Routes and clusters are configuration (the ReverseProxy section); this file only wires the
// cross-cutting concerns the gateway owns: rate limiting, forwarded headers and health.
// See ADR 0007.

WebApplicationBuilder builder = WebApplication.CreateBuilder(args);

builder.Services.AddReverseProxy()
    .LoadFromConfig(builder.Configuration.GetSection("ReverseProxy"));

builder.Services.AddGatewayRateLimiting(builder.Configuration);

builder.Services.Configure<GatewayOptions>(builder.Configuration.GetSection(GatewayOptions.SectionName));
builder.Services.AddHealthChecks()
    .AddCheck<ApiClusterHealthCheck>("api-cluster", tags: ["ready"]);

// Behind another proxy (the dashboard's nginx in Compose) the TCP peer is that proxy, so every
// browser would share one rate-limit partition. Trusting X-Forwarded-For restores the real
// client address. Off by default: trusted from the open internet, it would let any caller pick
// its own partition.
bool trustForwardedHeaders = builder.Configuration
    .GetSection(GatewayOptions.SectionName)
    .GetValue<bool>(nameof(GatewayOptions.TrustForwardedHeaders));

if (trustForwardedHeaders)
{
    builder.Services.Configure<ForwardedHeadersOptions>(options =>
    {
        options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
        options.ForwardLimit = 1;
        options.KnownNetworks.Clear();
        options.KnownProxies.Clear();
    });
}

WebApplication app = builder.Build();

if (trustForwardedHeaders)
{
    app.UseForwardedHeaders();
}

app.UseRateLimiter();

// Liveness: the process is up. Readiness: it can also route to at least one API destination.
// Neither is rate limited: orchestrator probes must never be throttled into a restart loop.
app.MapHealthChecks("/health/live", new() { Predicate = _ => false }).DisableRateLimiting();
app.MapHealthChecks("/health", new() { Predicate = check => check.Tags.Contains("ready") }).DisableRateLimiting();

app.MapReverseProxy();

app.Run();

/// <summary>
/// Exposed so that tests can host the gateway with <c>WebApplicationFactory&lt;GatewayProgram&gt;</c>
/// alongside the API's own <c>Program</c>. Top-level statements compile into an internal
/// <c>Program</c>; this public type only gives the test a name for this assembly.
/// </summary>
public sealed class GatewayProgram;
