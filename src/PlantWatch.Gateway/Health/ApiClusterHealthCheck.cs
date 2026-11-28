using Microsoft.Extensions.Diagnostics.HealthChecks;
using Microsoft.Extensions.Options;
using Yarp.ReverseProxy;
using Yarp.ReverseProxy.Model;

namespace PlantWatch.Gateway.Health;

/// <summary>Gateway settings, bound from the <c>Gateway</c> configuration section.</summary>
public sealed class GatewayOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "Gateway";

    /// <summary>YARP cluster id of the PlantWatch API.</summary>
    public string ApiClusterId { get; set; } = "plantwatch-api";

    /// <summary>
    /// Trust <c>X-Forwarded-For</c>/<c>X-Forwarded-Proto</c> from the immediate peer. Only for
    /// when the gateway is reachable exclusively through another proxy (nginx in Compose).
    /// </summary>
    public bool TrustForwardedHeaders { get; set; }
}

/// <summary>
/// Readiness check: the gateway is only useful if at least one API destination can take traffic.
/// </summary>
/// <remarks>
/// It does not call the API itself. YARP already probes every destination's <c>/health</c>
/// (active health checks) and watches proxied failures (passive health checks); this check reads
/// the resulting state, so readiness and routing decisions can never disagree.
/// </remarks>
public sealed class ApiClusterHealthCheck : IHealthCheck
{
    private readonly IProxyStateLookup _proxyState;
    private readonly GatewayOptions _options;

    /// <summary>Creates the check.</summary>
    public ApiClusterHealthCheck(IProxyStateLookup proxyState, IOptions<GatewayOptions> options)
    {
        _proxyState = proxyState;
        _options = options.Value;
    }

    /// <inheritdoc />
    public Task<HealthCheckResult> CheckHealthAsync(HealthCheckContext context, CancellationToken cancellationToken = default)
    {
        if (!_proxyState.TryGetCluster(_options.ApiClusterId, out ClusterState? cluster))
        {
            return Task.FromResult(HealthCheckResult.Unhealthy($"Cluster '{_options.ApiClusterId}' is not configured."));
        }

        int total = cluster.Destinations.Count;
        int available = cluster.DestinationsState.AvailableDestinations.Count;

        Dictionary<string, object> data = new()
        {
            ["cluster"] = _options.ApiClusterId,
            ["destinations"] = total,
            ["available"] = available,
        };

        HealthCheckResult result = available > 0
            ? HealthCheckResult.Healthy($"{available}/{total} API destinations available.", data)
            : HealthCheckResult.Unhealthy($"No API destination available (0/{total}).", data: data);

        return Task.FromResult(result);
    }
}
