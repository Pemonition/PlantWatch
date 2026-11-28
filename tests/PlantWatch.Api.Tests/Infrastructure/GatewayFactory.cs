using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Hosting;
using Yarp.ReverseProxy.Forwarder;

namespace PlantWatch.Api.Tests.Infrastructure;

/// <summary>
/// The real gateway host in memory, with YARP's outbound HTTP client replaced by the in-memory
/// handler of a downstream <see cref="TestServer"/>: requests go through the gateway's whole
/// pipeline (rate limiter, route matching, transforms, forwarder) without a socket.
/// </summary>
public sealed class GatewayFactory : WebApplicationFactory<GatewayProgram>
{
    private readonly Func<HttpMessageHandler> _downstream;
    private readonly IReadOnlyDictionary<string, string?> _settings;

    /// <param name="downstream">Creates a handler that reaches the downstream host.</param>
    /// <param name="settings">Configuration overrides, for example tighter rate limits.</param>
    public GatewayFactory(Func<HttpMessageHandler> downstream, IReadOnlyDictionary<string, string?>? settings = null)
    {
        _downstream = downstream;
        _settings = settings ?? new Dictionary<string, string?>();
    }

    /// <inheritdoc />
    protected override void ConfigureWebHost(IWebHostBuilder builder)
    {
        builder.UseEnvironment(Environments.Production);

        builder.ConfigureAppConfiguration((_, config) =>
        {
            Dictionary<string, string?> defaults = new()
            {
                // The probe would race the tests that set destination health by hand.
                ["ReverseProxy:Clusters:plantwatch-api:HealthCheck:Active:Enabled"] = "false",
            };

            foreach ((string key, string? value) in _settings)
            {
                defaults[key] = value;
            }

            config.AddInMemoryCollection(defaults);
        });

        builder.ConfigureTestServices(services =>
        {
            services.RemoveAll<IForwarderHttpClientFactory>();
            services.AddSingleton<IForwarderHttpClientFactory>(new InMemoryForwarderHttpClientFactory(_downstream));
        });
    }

    private sealed class InMemoryForwarderHttpClientFactory(Func<HttpMessageHandler> downstream) : IForwarderHttpClientFactory
    {
        public HttpMessageInvoker CreateClient(ForwarderHttpClientContext context) => new(downstream(), disposeHandler: true);
    }
}
