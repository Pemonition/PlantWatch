namespace PlantWatch.Application.Integration;

/// <summary>
/// Channel adapter: decodes one protocol's raw message and hands it to that protocol's
/// translator, producing the canonical model.
/// </summary>
/// <remarks>
/// Adapters must not throw for bad input from the field. A malformed frame is an expected
/// event on a plant floor, so it is reported as a failed <see cref="AdapterResult"/> and ends
/// up on the dead-letter channel with a reason, rather than as an exception that could tear
/// down a transport's receive loop.
/// </remarks>
public interface IProtocolAdapter
{
    /// <summary>Stable protocol name, for example <c>mqtt-json</c>.</summary>
    string Protocol { get; }

    /// <summary>Whether this adapter understands messages arriving at <paramref name="message"/>'s address.</summary>
    bool CanHandle(InboundMessage message);

    /// <summary>Decodes and translates the message.</summary>
    AdapterResult Adapt(InboundMessage message);
}

/// <summary>
/// Message translator: maps one protocol-specific, already-decoded message into the
/// canonical model.
/// </summary>
/// <remarks>
/// Decoding (bytes to a protocol type) and translation (protocol type to canonical model) are
/// kept apart on purpose: the first is about the wire format, the second about meaning —
/// clamping, defaults, which field is authoritative — and each is easier to test on its own.
/// </remarks>
/// <typeparam name="TSource">The protocol-specific message type.</typeparam>
public interface IMessageTranslator<in TSource>
{
    /// <summary>Translates <paramref name="source"/>.</summary>
    /// <param name="source">The decoded protocol message.</param>
    /// <param name="addressMachineCode">Machine code taken from the transport address, which is authoritative (ADR 0004); null when the address carries none.</param>
    /// <param name="receivedAt">Server receipt time, used when the source carries no timestamp.</param>
    CanonicalTelemetry Translate(TSource source, string? addressMachineCode, DateTimeOffset receivedAt);
}

/// <summary>Outcome of <see cref="IProtocolAdapter.Adapt"/>: a canonical message or a reason it could not be produced.</summary>
public sealed record AdapterResult
{
    private AdapterResult(CanonicalTelemetry? message, string? error)
    {
        Message = message;
        Error = error;
    }

    /// <summary>The translated message; null on failure.</summary>
    public CanonicalTelemetry? Message { get; }

    /// <summary>Why adaptation failed; null on success.</summary>
    public string? Error { get; }

    /// <summary>Whether a canonical message was produced.</summary>
    public bool IsSuccess => Message is not null;

    /// <summary>Creates a successful result.</summary>
    public static AdapterResult Success(CanonicalTelemetry message) => new(message, null);

    /// <summary>Creates a failed result.</summary>
    public static AdapterResult Failure(string error) => new(null, error);
}
