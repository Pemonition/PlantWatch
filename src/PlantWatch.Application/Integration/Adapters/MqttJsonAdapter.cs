using System.Text;
using System.Text.Json;
using PlantWatch.Application.Dtos;

namespace PlantWatch.Application.Integration.Adapters;

/// <summary>
/// Adapter for the v1 contract: UTF-8 JSON <see cref="TelemetryMessage"/> on
/// <c>plantwatch/{machineCode}/telemetry</c> (ADR 0004).
/// </summary>
public sealed class MqttJsonAdapter : IProtocolAdapter
{
    /// <summary>Protocol name reported on canonical messages.</summary>
    public const string ProtocolName = "mqtt-json";

    /// <summary>Topic channel suffix this adapter listens on.</summary>
    public const string Channel = "telemetry";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        PropertyNameCaseInsensitive = true
    };

    private readonly IMessageTranslator<TelemetryMessage> _translator;

    /// <summary>Creates the adapter.</summary>
    public MqttJsonAdapter(IMessageTranslator<TelemetryMessage> translator) => _translator = translator;

    /// <inheritdoc />
    public string Protocol => ProtocolName;

    /// <inheritdoc />
    public bool CanHandle(InboundMessage message) => TopicAddress.IsChannel(message.Address, Channel);

    /// <inheritdoc />
    public AdapterResult Adapt(InboundMessage message)
    {
        TelemetryMessage? decoded;

        try
        {
            string json = Encoding.UTF8.GetString(message.Payload.Span);
            decoded = JsonSerializer.Deserialize<TelemetryMessage>(json, JsonOptions);
        }
        catch (JsonException ex)
        {
            return AdapterResult.Failure($"Malformed JSON: {ex.Message}");
        }

        if (decoded is null)
        {
            return AdapterResult.Failure("Empty JSON payload.");
        }

        string? topicCode = TopicAddress.TryParse(message.Address, out string code, out _) ? code : null;
        return AdapterResult.Success(_translator.Translate(decoded, topicCode, message.ReceivedAt));
    }
}

/// <summary>
/// Translates the v1 JSON wire contract into the canonical model, applying the normalisation
/// rules from ADR 0004.
/// </summary>
public sealed class TelemetryMessageTranslator : IMessageTranslator<TelemetryMessage>
{
    /// <inheritdoc />
    public CanonicalTelemetry Translate(TelemetryMessage source, string? addressMachineCode, DateTimeOffset receivedAt)
    {
        // The topic is authoritative: a device that lies in the body but publishes on its own
        // topic must not be able to write to another machine.
        string machineCode = !string.IsNullOrWhiteSpace(addressMachineCode)
            ? addressMachineCode
            : source.MachineCode ?? string.Empty;

        int pieces = Math.Max(0, source.PiecesProduced);

        return new CanonicalTelemetry(
            MachineCode: machineCode.Trim(),
            Timestamp: source.Timestamp == default ? receivedAt.ToUniversalTime() : source.Timestamp.ToUniversalTime(),
            PiecesProduced: pieces,
            RejectedPieces: Math.Clamp(source.RejectedPieces, 0, pieces),
            IsRunning: source.IsRunning,
            SourceProtocol: MqttJsonAdapter.ProtocolName);
    }
}
