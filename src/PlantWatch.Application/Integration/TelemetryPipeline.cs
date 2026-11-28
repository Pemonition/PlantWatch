using PlantWatch.Application.Integration.Routing;

namespace PlantWatch.Application.Integration;

/// <summary>Where a message ended up after <see cref="TelemetryPipeline.ProcessAsync"/>.</summary>
/// <param name="Protocol">Adapter that handled it; null when none matched.</param>
/// <param name="Route">Route the router selected; null when the message never reached the router.</param>
/// <param name="Error">Adapter-stage failure reason; null when the message was translated.</param>
public sealed record PipelineOutcome(string? Protocol, string? Route, string? Error);

/// <summary>
/// The inbound integration pipeline: adapter selection → decode + translate → content-based
/// routing, with a dead-letter channel at every stage that can fail.
/// </summary>
/// <remarks>
/// Transports call this with an <see cref="InboundMessage"/> and nothing else. The pipeline
/// never throws for bad field data; exceptions that do escape (a database outage inside a
/// destination) are infrastructure failures and are left to the transport to log, exactly as
/// in v1.
/// </remarks>
public sealed class TelemetryPipeline
{
    private readonly IReadOnlyList<IProtocolAdapter> _adapters;
    private readonly ContentBasedRouter _router;
    private readonly IDeadLetterChannel _deadLetters;

    /// <summary>Creates the pipeline.</summary>
    public TelemetryPipeline(
        IEnumerable<IProtocolAdapter> adapters,
        ContentBasedRouter router,
        IDeadLetterChannel deadLetters)
    {
        _adapters = adapters.ToList();
        _router = router;
        _deadLetters = deadLetters;
    }

    /// <summary>Processes one inbound message end to end.</summary>
    public async Task<PipelineOutcome> ProcessAsync(InboundMessage message, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(message);

        IProtocolAdapter? adapter = _adapters.FirstOrDefault(a => a.CanHandle(message));

        if (adapter is null)
        {
            const string reason = "No protocol adapter handles this address.";
            await _deadLetters.PublishAsync(
                new DeadLetter(DeadLetterStages.Adapter, reason, message.Address),
                cancellationToken);
            return new PipelineOutcome(null, null, reason);
        }

        AdapterResult result = adapter.Adapt(message);

        if (!result.IsSuccess)
        {
            await _deadLetters.PublishAsync(
                new DeadLetter(DeadLetterStages.Adapter, $"[{adapter.Protocol}] {result.Error}", message.Address),
                cancellationToken);
            return new PipelineOutcome(adapter.Protocol, null, result.Error);
        }

        RouteRule route = await _router.RouteAsync(result.Message!, message.Address, cancellationToken);
        return new PipelineOutcome(adapter.Protocol, route.Name, null);
    }
}
