using Asp.Versioning;
using Asp.Versioning.Builder;
using PlantWatch.Api.Contracts;
using PlantWatch.Application.Dtos;
using PlantWatch.Application.Machines;
using PlantWatch.Application.Oee;

namespace PlantWatch.Api.Endpoints;

/// <summary>
/// Minimal API route definitions for machines, readings and OEE.
/// </summary>
/// <remarks>
/// <para>
/// Endpoints are grouped in an extension method rather than written inline in
/// <c>Program.cs</c>: the host file stays a readable description of how the application is
/// assembled, and route changes are reviewed in a file that only contains routes.
/// </para>
/// <para>
/// The routes are versioned (ADR 0007). Each one is reachable at <c>/api/v{version}/machines…</c>
/// and at the original, unversioned <c>/api/machines…</c>, where the version comes from the
/// <c>X-Api-Version</c> header or the <c>api-version</c> query string and defaults to 1.0 — so
/// v1 clients, including the dashboard, keep working unchanged.
/// </para>
/// </remarks>
public static class MachineEndpoints
{
    /// <summary>Default page size for the readings endpoint.</summary>
    private const int DefaultTake = 100;

    /// <summary>Maps every machine-related route onto the application.</summary>
    public static IEndpointRouteBuilder MapMachineEndpoints(this IEndpointRouteBuilder app)
    {
        ApiVersionSet versions = app.NewApiVersionSet("Machines")
            .HasDeprecatedApiVersion(ApiVersions.V1)
            .HasApiVersion(ApiVersions.V2)
            .ReportApiVersions()
            .Build();

        RouteGroupBuilder versioned = app.MapGroup("/api/v{version:apiVersion}/machines")
            .WithApiVersionSet(versions)
            .WithTags("Machines")
            .RequireAuthorization("TelemetryReader");
        MapRoutes(versioned, nameRoutes: true);

        // Same handlers on the v1 paths. Hidden from OpenAPI so each version's document lists
        // every operation once, at its versioned path.
        RouteGroupBuilder unversioned = app.MapGroup("/api/machines")
            .WithApiVersionSet(versions)
            .ExcludeFromDescription()
            .RequireAuthorization("TelemetryReader");
        MapRoutes(unversioned, nameRoutes: false);

        return app;
    }

    /// <summary>
    /// Maps the routes onto one group. Route names must be unique per application, so only the
    /// versioned group names its routes.
    /// </summary>
    private static void MapRoutes(RouteGroupBuilder group, bool nameRoutes)
    {
        group.MapGet("/", async (MachineQueryService service, CancellationToken ct) =>
                Results.Ok(await service.GetMachinesAsync(ct)))
            .MapToApiVersion(ApiVersions.V1)
            .Named(nameRoutes, "GetMachinesV1")
            .WithSummary("Lists every monitored machine as a bare array (v1, deprecated).")
            .Produces<IReadOnlyList<MachineDto>>();

        group.MapGet("/", async (MachineQueryService service, CancellationToken ct) =>
            {
                IReadOnlyList<MachineDto> machines = await service.GetMachinesAsync(ct);
                return Results.Ok(new MachineListResponse(machines, machines.Count));
            })
            .MapToApiVersion(ApiVersions.V2)
            .Named(nameRoutes, "GetMachinesV2")
            .WithSummary("Lists every monitored machine in a collection envelope (v2).")
            .Produces<MachineListResponse>();

        // OEE and readings did not change between versions: no MapToApiVersion means the
        // endpoint serves every version in the set.
        group.MapGet("/{code}/oee", async (
                string code,
                DateTimeOffset? from,
                DateTimeOffset? to,
                OeeQueryService service,
                CancellationToken ct) =>
            {
                // Default to the last 8 hours: one shift, which is the window a supervisor
                // actually asks about when they open the dashboard without typing dates.
                DateTimeOffset end = to ?? DateTimeOffset.UtcNow;
                DateTimeOffset start = from ?? end.AddHours(-8);

                OeeDto? result = await service.GetForPeriodAsync(code, start, end, ct);

                return result is null
                    ? Results.NotFound(new { message = $"Unknown machine code '{code}'." })
                    : Results.Ok(result);
            })
            .Named(nameRoutes, "GetMachineOee")
            .WithSummary("Computes availability, performance, quality and OEE for a period.")
            .Produces<OeeDto>()
            .Produces(StatusCodes.Status404NotFound);

        group.MapGet("/{code}/readings", async (
                string code,
                int? take,
                MachineQueryService service,
                CancellationToken ct) =>
            {
                IReadOnlyList<ReadingDto>? readings =
                    await service.GetLatestReadingsAsync(code, take ?? DefaultTake, ct);

                return readings is null
                    ? Results.NotFound(new { message = $"Unknown machine code '{code}'." })
                    : Results.Ok(readings);
            })
            .Named(nameRoutes, "GetMachineReadings")
            .WithSummary("Returns the most recent telemetry samples, newest first.")
            .Produces<IReadOnlyList<ReadingDto>>()
            .Produces(StatusCodes.Status404NotFound);
    }

    private static RouteHandlerBuilder Named(this RouteHandlerBuilder builder, bool apply, string name) =>
        apply ? builder.WithName(name) : builder;
}
