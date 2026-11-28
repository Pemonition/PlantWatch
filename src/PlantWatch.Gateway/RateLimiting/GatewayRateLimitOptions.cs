using System.ComponentModel.DataAnnotations;

namespace PlantWatch.Gateway.RateLimiting;

/// <summary>
/// Rate-limit settings, bound from the <c>RateLimiting</c> configuration section.
/// </summary>
/// <remarks>
/// Two limiters with two different jobs (ADR 0007):
/// <list type="bullet">
/// <item><see cref="PerIpFixedWindow"/> is a coarse abuse ceiling applied to every proxied
/// request, partitioned by the caller's IP address. A client cannot dodge it by changing a
/// header.</item>
/// <item><see cref="PerClientTokenBucket"/> is the fair-share limit on <c>/api</c>, partitioned by
/// client identity. It allows short bursts (a dashboard loading three panels at once) while
/// capping the sustained rate.</item>
/// </list>
/// </remarks>
public sealed class GatewayRateLimitOptions
{
    /// <summary>Configuration section name.</summary>
    public const string SectionName = "RateLimiting";

    /// <summary>
    /// Header that identifies the calling client for the token bucket. Requests without it
    /// fall back to their IP address. The v2 auth phase (JWT) replaces this with the token subject.
    /// </summary>
    [Required]
    public string ClientIdHeader { get; set; } = "X-Client-Id";

    /// <summary>Fixed-window ceiling per IP address, across every proxied route.</summary>
    [Required]
    public FixedWindowSettings PerIpFixedWindow { get; set; } = new();

    /// <summary>Token bucket per client on the <c>/api</c> routes.</summary>
    [Required]
    public TokenBucketSettings PerClientTokenBucket { get; set; } = new();
}

/// <summary>Fixed-window limiter settings.</summary>
public sealed class FixedWindowSettings
{
    /// <summary>Requests allowed per window.</summary>
    [Range(1, int.MaxValue)]
    public int PermitLimit { get; set; } = 600;

    /// <summary>Window length.</summary>
    public TimeSpan Window { get; set; } = TimeSpan.FromMinutes(1);
}

/// <summary>Token-bucket limiter settings.</summary>
public sealed class TokenBucketSettings
{
    /// <summary>Bucket size: the largest burst a client can send at once.</summary>
    [Range(1, int.MaxValue)]
    public int TokenLimit { get; set; } = 40;

    /// <summary>Tokens added back every <see cref="ReplenishmentPeriod"/>: the sustained rate.</summary>
    [Range(1, int.MaxValue)]
    public int TokensPerPeriod { get; set; } = 20;

    /// <summary>How often tokens are added back.</summary>
    public TimeSpan ReplenishmentPeriod { get; set; } = TimeSpan.FromSeconds(1);
}
