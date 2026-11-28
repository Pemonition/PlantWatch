namespace PlantWatch.Application.Integration.Routing;

/// <summary>A canonical message on its way to a destination, with the route that selected it.</summary>
/// <param name="Message">The canonical message.</param>
/// <param name="Address">Transport address it arrived on.</param>
/// <param name="Route">The rule that matched, or the fallback route.</param>
public sealed record RoutedMessage(CanonicalTelemetry Message, string Address, RouteRule Route);

/// <summary>A destination a router can deliver to.</summary>
public interface ITelemetryHandler
{
    /// <summary>Handles one routed message.</summary>
    Task HandleAsync(RoutedMessage message, CancellationToken cancellationToken = default);
}

/// <summary>
/// One entry of a routing table: a named predicate over message content and the destination
/// that receives the messages it matches.
/// </summary>
/// <param name="Name">Short stable name, used in logs and tests.</param>
/// <param name="Description">Why the rule exists; becomes the reason when the destination is the dead-letter channel.</param>
/// <param name="Matches">Predicate over the canonical message content.</param>
/// <param name="Destination">Handler that receives matching messages.</param>
public sealed record RouteRule(
    string Name,
    string Description,
    Func<CanonicalTelemetry, bool> Matches,
    ITelemetryHandler Destination);

/// <summary>
/// Content-based router: inspects each canonical message and delivers it to exactly one
/// destination — the first rule whose predicate matches, or the fallback.
/// </summary>
/// <remarks>
/// First-match-wins with an explicit fallback keeps the table readable top to bottom, like a
/// firewall rule list, and guarantees every message lands somewhere: there is no path on which
/// a message is silently dropped. Because the router only sees the canonical model, a rule
/// written once applies to every protocol. See ADR 0006.
/// </remarks>
public sealed class ContentBasedRouter
{
    private readonly IReadOnlyList<RouteRule> _rules;
    private readonly RouteRule _fallback;

    /// <summary>Creates a router over an ordered rule list and a fallback destination.</summary>
    public ContentBasedRouter(IEnumerable<RouteRule> rules, ITelemetryHandler fallback, string fallbackName = "default")
    {
        ArgumentNullException.ThrowIfNull(rules);
        ArgumentNullException.ThrowIfNull(fallback);

        _rules = rules.ToList();

        List<string> duplicates = _rules
            .GroupBy(r => r.Name, StringComparer.Ordinal)
            .Where(g => g.Count() > 1)
            .Select(g => g.Key)
            .ToList();

        if (duplicates.Count > 0)
        {
            throw new ArgumentException($"Duplicate route names: {string.Join(", ", duplicates)}.", nameof(rules));
        }

        _fallback = new RouteRule(fallbackName, "No rule matched.", _ => true, fallback);
    }

    /// <summary>The configured rules, in evaluation order (fallback excluded).</summary>
    public IReadOnlyList<RouteRule> Rules => _rules;

    /// <summary>Selects the route for <paramref name="message"/> without delivering it.</summary>
    public RouteRule Select(CanonicalTelemetry message)
    {
        ArgumentNullException.ThrowIfNull(message);

        foreach (RouteRule rule in _rules)
        {
            if (rule.Matches(message))
            {
                return rule;
            }
        }

        return _fallback;
    }

    /// <summary>Delivers <paramref name="message"/> to its route and returns the route taken.</summary>
    public async Task<RouteRule> RouteAsync(
        CanonicalTelemetry message,
        string address,
        CancellationToken cancellationToken = default)
    {
        RouteRule route = Select(message);
        await route.Destination.HandleAsync(new RoutedMessage(message, address, route), cancellationToken);
        return route;
    }
}

/// <summary>Destination that forwards routed messages to the dead-letter channel, citing the rule.</summary>
public sealed class DeadLetterRouteHandler : ITelemetryHandler
{
    private readonly IDeadLetterChannel _deadLetters;

    /// <summary>Creates the handler.</summary>
    public DeadLetterRouteHandler(IDeadLetterChannel deadLetters) => _deadLetters = deadLetters;

    /// <inheritdoc />
    public Task HandleAsync(RoutedMessage message, CancellationToken cancellationToken = default) =>
        _deadLetters.PublishAsync(
            new DeadLetter(
                DeadLetterStages.Routing,
                $"Route '{message.Route.Name}': {message.Route.Description}",
                message.Address,
                message.Message),
            cancellationToken);
}

/// <summary>The routing table PlantWatch runs with.</summary>
public static class TelemetryRoutes
{
    /// <summary>Route name for messages with no machine identity.</summary>
    public const string MissingMachineCode = "missing-machine-code";

    /// <summary>Route name for the fallback: persist and broadcast.</summary>
    public const string Ingest = "ingest";

    /// <summary>
    /// Builds the default router: messages without a machine code are dead-lettered, everything
    /// else is ingested.
    /// </summary>
    public static ContentBasedRouter CreateDefault(ITelemetryHandler ingestion, IDeadLetterChannel deadLetters)
    {
        DeadLetterRouteHandler deadLetter = new(deadLetters);

        RouteRule[] rules =
        [
            new(
                MissingMachineCode,
                "Neither the address nor the payload identifies a machine.",
                m => string.IsNullOrWhiteSpace(m.MachineCode),
                deadLetter)
        ];

        return new ContentBasedRouter(rules, ingestion, Ingest);
    }
}
