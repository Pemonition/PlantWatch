namespace PlantWatch.Application.Integration;

/// <summary>
/// A raw message as it arrived from a transport, before any protocol-specific decoding.
/// </summary>
/// <remarks>
/// This is the only shape a transport (the MQTT client today, a Modbus poller or an OPC UA
/// subscription tomorrow) has to produce. Everything downstream of it — adapters, translators,
/// the router — is transport-agnostic and testable without a broker.
/// </remarks>
/// <param name="Address">Where the message came from: an MQTT topic, a Modbus endpoint, an OPC UA node id.</param>
/// <param name="Payload">The undecoded bytes exactly as received.</param>
/// <param name="ReceivedAt">Server clock at receipt; used when the device sends no timestamp.</param>
public sealed record InboundMessage(string Address, ReadOnlyMemory<byte> Payload, DateTimeOffset ReceivedAt);
