using PlantWatch.Application.Dtos;

namespace PlantWatch.Api.Contracts;

/// <summary>
/// v2 response for <c>GET /api/v2/machines</c>: the machines wrapped in a collection envelope.
/// </summary>
/// <remarks>
/// This is the breaking change that justifies v2 (ADR 0007). A bare JSON array cannot grow: any
/// metadata (a count today, paging links or a plant id later) needs an object at the root.
/// It lives in the API layer because it is a wire shape, not a use-case result.
/// </remarks>
/// <param name="Items">The machines.</param>
/// <param name="Count">Number of items in <paramref name="Items"/>.</param>
public record MachineListResponse(IReadOnlyList<MachineDto> Items, int Count);
