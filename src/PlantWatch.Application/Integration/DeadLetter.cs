using Microsoft.Extensions.Logging;

namespace PlantWatch.Application.Integration;

/// <summary>
/// A message that could not be processed, with the reason and the stage that rejected it.
/// </summary>
/// <param name="Stage">Pipeline stage that gave up: see <see cref="DeadLetterStages"/>.</param>
/// <param name="Reason">Human-readable reason, specific enough to fix the device or configuration.</param>
/// <param name="Address">Transport address the message arrived on, when known.</param>
/// <param name="Message">The canonical message, when translation got that far.</param>
public sealed record DeadLetter(string Stage, string Reason, string? Address, CanonicalTelemetry? Message = null);

/// <summary>Names of the pipeline stages that can dead-letter a message.</summary>
public static class DeadLetterStages
{
    /// <summary>No adapter matched the address, or the adapter could not decode the payload.</summary>
    public const string Adapter = "adapter";

    /// <summary>A routing rule sent the message to the dead-letter channel.</summary>
    public const string Routing = "routing";

    /// <summary>The ingestion handler refused the message (for example an unknown machine).</summary>
    public const string Ingestion = "ingestion";
}

/// <summary>
/// Dead-letter channel: where messages the pipeline cannot process go, instead of vanishing.
/// </summary>
public interface IDeadLetterChannel
{
    /// <summary>Records a message that could not be processed.</summary>
    Task PublishAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default);
}

/// <summary>
/// Dead-letter channel that writes each rejected message to the log as a structured warning.
/// </summary>
/// <remarks>
/// This preserves the v1 behaviour — discarded telemetry was logged as a warning — behind the
/// new seam. A persistent dead-letter table or an MQTT <c>plantwatch/deadletter</c> topic can
/// replace it without touching the pipeline.
/// </remarks>
public sealed class LoggingDeadLetterChannel : IDeadLetterChannel
{
    private readonly ILogger<LoggingDeadLetterChannel> _logger;

    /// <summary>Creates the channel.</summary>
    public LoggingDeadLetterChannel(ILogger<LoggingDeadLetterChannel> logger) => _logger = logger;

    /// <inheritdoc />
    public Task PublishAsync(DeadLetter deadLetter, CancellationToken cancellationToken = default)
    {
        _logger.LogWarning(
            "Dead-lettered message at {Stage} from {Address} ({Protocol}, machine {MachineCode}): {Reason}",
            deadLetter.Stage,
            deadLetter.Address ?? "(unknown)",
            deadLetter.Message?.SourceProtocol ?? "(untranslated)",
            deadLetter.Message?.MachineCode ?? "(unknown)",
            deadLetter.Reason);

        return Task.CompletedTask;
    }
}
