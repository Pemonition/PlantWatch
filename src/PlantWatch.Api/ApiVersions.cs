using Asp.Versioning;

namespace PlantWatch.Api;

/// <summary>
/// The public API versions, and how a client selects one (ADR 0007).
/// </summary>
public static class ApiVersions
{
    /// <summary>v1: the original contract. Deprecated, still served; the default when none is asked for.</summary>
    public static readonly ApiVersion V1 = new(1, 0);

    /// <summary>v2: the machine list moves into a collection envelope.</summary>
    public static readonly ApiVersion V2 = new(2, 0);

    /// <summary>Request header that selects a version on unversioned paths.</summary>
    public const string HeaderName = "X-Api-Version";

    /// <summary>Query-string parameter that selects a version on unversioned paths.</summary>
    public const string QueryParameterName = "api-version";

    /// <summary>
    /// Registers API versioning: URL segment, header or query string, defaulting to v1, with
    /// supported/deprecated versions reported on every response.
    /// </summary>
    public static IServiceCollection AddPlantWatchApiVersioning(this IServiceCollection services)
    {
        services
            .AddApiVersioning(options =>
            {
                options.DefaultApiVersion = V1;
                // Unversioned requests are v1 requests: that is the contract v1 clients were
                // given, and breaking them is exactly what versioning exists to avoid.
                options.AssumeDefaultVersionWhenUnspecified = true;
                options.ReportApiVersions = true;
                options.ApiVersionReader = ApiVersionReader.Combine(
                    new UrlSegmentApiVersionReader(),
                    new HeaderApiVersionReader(HeaderName),
                    new QueryStringApiVersionReader(QueryParameterName));
            })
            .AddApiExplorer(options =>
            {
                // One OpenAPI document per version, named "v1", "v2", with the version
                // substituted into the path instead of shown as a parameter.
                options.GroupNameFormat = "'v'V";
                options.SubstituteApiVersionInUrl = true;
            });

        return services;
    }
}
