using Microsoft.Extensions.Logging;
using PlantWatch.Application.Abstractions;
using PlantWatch.Application.Dtos;
using PlantWatch.Application.Integration.Routing;
using PlantWatch.Domain.Machines;

namespace PlantWatch.Application.Integration;

/// <summary>Ingestion behaviour that used to live in the MQTT service's options.</summary>
/// <param name="AutoRegisterUnknownMachines">Whether an unknown machine code registers a new machine.</param>
/// <param name="DefaultIdealCycleSeconds">Ideal cycle time given to auto-registered machines.</param>
public sealed record IngestionSettings(bool AutoRegisterUnknownMachines = true, double DefaultIdealCycleSeconds = 30d);

/// <summary>
/// The router's main destination: persists a canonical sample and pushes it to dashboards.
/// </summary>
/// <remarks>
/// This is the v1 <c>MqttIngestionService.IngestAsync</c> moved behind the router, unchanged in
/// behaviour, so that it no longer knows MQTT exists. Unknown machines with auto-registration
/// off now go to the dead-letter channel instead of only a log line.
/// </remarks>
public sealed class TelemetryIngestionHandler : ITelemetryHandler
{
    private readonly IMachineRepository _machines;
    private readonly IReadingRepository _readings;
    private readonly ITelemetryBroadcaster _broadcaster;
    private readonly IDeadLetterChannel _deadLetters;
    private readonly IngestionSettings _settings;
    private readonly ILogger<TelemetryIngestionHandler> _logger;

    /// <summary>Creates the handler.</summary>
    public TelemetryIngestionHandler(
        IMachineRepository machines,
        IReadingRepository readings,
        ITelemetryBroadcaster broadcaster,
        IDeadLetterChannel deadLetters,
        IngestionSettings settings,
        ILogger<TelemetryIngestionHandler> logger)
    {
        _machines = machines;
        _readings = readings;
        _broadcaster = broadcaster;
        _deadLetters = deadLetters;
        _settings = settings;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task HandleAsync(RoutedMessage routed, CancellationToken cancellationToken = default)
    {
        CanonicalTelemetry message = routed.Message;
        Machine? machine = await _machines.GetByCodeAsync(message.MachineCode, cancellationToken);

        if (machine is null)
        {
            if (!_settings.AutoRegisterUnknownMachines)
            {
                await _deadLetters.PublishAsync(
                    new DeadLetter(
                        DeadLetterStages.Ingestion,
                        $"Unknown machine '{message.MachineCode}' and auto-registration is off.",
                        routed.Address,
                        message),
                    cancellationToken);
                return;
            }

            machine = new Machine
            {
                Code = message.MachineCode,
                Name = message.MachineCode,
                IdealCycleSeconds = _settings.DefaultIdealCycleSeconds
            };

            await _machines.AddAsync(machine, cancellationToken);
            await _machines.SaveChangesAsync(cancellationToken);

            _logger.LogInformation(
                "Auto-registered machine {Code} from {Protocol}",
                message.MachineCode,
                message.SourceProtocol);
        }

        SensorReading reading = new()
        {
            MachineId = machine.Id,
            Timestamp = message.Timestamp,
            PiecesProduced = message.PiecesProduced,
            RejectedPieces = message.RejectedPieces,
            IsRunning = message.IsRunning
        };

        await _readings.AddAsync(reading, cancellationToken);
        await _readings.SaveChangesAsync(cancellationToken);

        await _broadcaster.BroadcastReadingAsync(
            new ReadingDto(machine.Code, reading.Timestamp, reading.PiecesProduced, reading.RejectedPieces, reading.IsRunning),
            cancellationToken);
    }
}
