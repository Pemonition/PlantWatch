namespace PlantWatch.Gateway.RateLimiting;

/// <summary>
/// Derives rate-limit partition keys from a request.
/// </summary>
/// <remarks>
/// Kept as pure functions over <see cref="HttpContext"/> so the partitioning rules — the part of
/// rate limiting that decides who gets throttled — are readable in one place and unit-testable.
/// </remarks>
public static class ClientPartition
{
    /// <summary>Longest client id honoured; anything longer is treated as absent.</summary>
    public const int MaxClientIdLength = 64;

    /// <summary>Address used when the connection has none (in-process test hosts).</summary>
    public const string UnknownAddress = "unknown";

    /// <summary>Partition key for the per-IP fixed window.</summary>
    public static string ForAddress(HttpContext context) =>
        "ip:" + (context.Connection.RemoteIpAddress?.ToString() ?? UnknownAddress);

    /// <summary>
    /// Partition key for the per-client token bucket: the client id header when present and
    /// sane, otherwise the caller's address.
    /// </summary>
    public static string ForClient(HttpContext context, string clientIdHeader)
    {
        string? clientId = context.Request.Headers[clientIdHeader].FirstOrDefault()?.Trim();

        return string.IsNullOrEmpty(clientId) || clientId.Length > MaxClientIdLength
            ? ForAddress(context)
            : "client:" + clientId;
    }
}
