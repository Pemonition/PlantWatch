using System.Globalization;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;

namespace PlantWatch.Gateway.RateLimiting;

/// <summary>
/// Registers the gateway's rate limiters on top of ASP.NET Core's built-in rate-limiting
/// middleware (ADR 0007).
/// </summary>
public static class RateLimitingSetup
{
    /// <summary>
    /// Name of the per-client token-bucket policy. YARP routes opt in with
    /// <c>"RateLimiterPolicy": "per-client-token-bucket"</c> in configuration.
    /// </summary>
    public const string PerClientTokenBucketPolicy = "per-client-token-bucket";

    /// <summary>Adds the global per-IP fixed window and the named per-client token bucket.</summary>
    public static IServiceCollection AddGatewayRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddOptions<GatewayRateLimitOptions>()
            .Bind(configuration.GetSection(GatewayRateLimitOptions.SectionName))
            .ValidateDataAnnotations()
            .ValidateOnStart();

        services.AddRateLimiter(_ => { });

        // Configured through the options pipeline rather than inline, so the limits come from
        // IOptions<GatewayRateLimitOptions>: configuration, environment variables, or a test.
        services.AddOptions<RateLimiterOptions>()
            .Configure<IOptions<GatewayRateLimitOptions>>((limiter, gatewayOptions) =>
            {
                GatewayRateLimitOptions settings = gatewayOptions.Value;

                limiter.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

                limiter.GlobalLimiter = PartitionedRateLimiter.Create<HttpContext, string>(context =>
                    RateLimitPartition.GetFixedWindowLimiter(
                        ClientPartition.ForAddress(context),
                        _ => new FixedWindowRateLimiterOptions
                        {
                            PermitLimit = settings.PerIpFixedWindow.PermitLimit,
                            Window = settings.PerIpFixedWindow.Window,
                            QueueLimit = 0,
                        }));

                limiter.AddPolicy(PerClientTokenBucketPolicy, context =>
                    RateLimitPartition.GetTokenBucketLimiter(
                        ClientPartition.ForClient(context, settings.ClientIdHeader),
                        _ => new TokenBucketRateLimiterOptions
                        {
                            TokenLimit = settings.PerClientTokenBucket.TokenLimit,
                            TokensPerPeriod = settings.PerClientTokenBucket.TokensPerPeriod,
                            ReplenishmentPeriod = settings.PerClientTokenBucket.ReplenishmentPeriod,
                            AutoReplenishment = true,
                            // No queue: a throttled client is told to back off immediately
                            // instead of holding a connection open on the gateway.
                            QueueLimit = 0,
                        }));

                limiter.OnRejected = WriteRejectionAsync;
            });

        return services;
    }

    /// <summary>
    /// Writes a 429 with <c>Retry-After</c> and an RFC 9457 problem body, and logs who was
    /// throttled on which path.
    /// </summary>
    private static async ValueTask WriteRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        HttpContext http = context.HttpContext;

        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out TimeSpan retryAfter))
        {
            // Retry-After is whole seconds; round up so a client that obeys it is not
            // rejected again for arriving a fraction of a second early.
            http.Response.Headers.RetryAfter =
                Math.Max(1, (int)Math.Ceiling(retryAfter.TotalSeconds)).ToString(CultureInfo.InvariantCulture);
        }

        ILogger logger = http.RequestServices.GetRequiredService<ILoggerFactory>()
            .CreateLogger("PlantWatch.Gateway.RateLimiting");
        logger.LogWarning(
            "Rate limit exceeded for {Partition} on {Method} {Path}",
            ClientPartition.ForAddress(http),
            http.Request.Method,
            http.Request.Path);

        ProblemDetails problem = new()
        {
            Status = StatusCodes.Status429TooManyRequests,
            Title = "Too many requests",
            Detail = "The request rate limit was exceeded. Retry after the number of seconds in the Retry-After header.",
            Type = "https://www.rfc-editor.org/rfc/rfc6585#section-4",
        };

        await http.Response.WriteAsJsonAsync(problem, options: null, contentType: "application/problem+json", cancellationToken);
    }
}
