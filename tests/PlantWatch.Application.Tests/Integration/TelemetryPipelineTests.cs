using Microsoft.Extensions.Logging.Abstractions;
using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Adapters;
using PlantWatch.Application.Integration.Routing;
using PlantWatch.Domain.Machines;

namespace PlantWatch.Application.Tests.Integration;

/// <summary>
/// End-to-end over the in-memory doubles: raw bytes in, persisted reading and broadcast out.
/// </summary>
public class TelemetryPipelineTests
{
    private readonly InMemoryMachineRepository _machines = new();
    private readonly InMemoryReadingRepository _readings = new();
    private readonly RecordingBroadcaster _broadcaster = new();
    private readonly InMemoryDeadLetterChannel _deadLetters = new();

    private TelemetryPipeline CreatePipeline(IngestionSettings? settings = null)
    {
        TelemetryIngestionHandler ingestion = new(
            _machines,
            _readings,
            _broadcaster,
            _deadLetters,
            settings ?? new IngestionSettings(),
            NullLogger<TelemetryIngestionHandler>.Instance);

        return new TelemetryPipeline(
            [new MqttJsonAdapter(new TelemetryMessageTranslator()), new ModbusRegisterAdapter(new ModbusFrameTranslator())],
            TelemetryRoutes.CreateDefault(ingestion, _deadLetters),
            _deadLetters);
    }

    [Fact]
    public async Task Json_and_modbus_samples_with_the_same_content_produce_the_same_reading()
    {
        _machines.Machines.Add(new Machine { Code = "PRESS-01", Name = "Press", IdealCycleSeconds = 12 });
        TelemetryPipeline pipeline = CreatePipeline();
        DateTimeOffset at = new(2026, 10, 1, 12, 0, 5, TimeSpan.Zero);

        PipelineOutcome json = await pipeline.ProcessAsync(Messages.Json(
            "plantwatch/PRESS-01/telemetry",
            """{"timestamp":"2026-10-01T12:00:05Z","piecesProduced":4,"rejectedPieces":1,"isRunning":true}"""));

        PipelineOutcome modbus = await pipeline.ProcessAsync(Messages.Raw(
            "plantwatch/PRESS-01/modbus",
            Messages.ModbusFrame(1, Messages.Sample((uint)at.ToUnixTimeSeconds(), 4, 1, running: true))));

        Assert.Equal(new PipelineOutcome("mqtt-json", TelemetryRoutes.Ingest, null), json);
        Assert.Equal(new PipelineOutcome("modbus-registers", TelemetryRoutes.Ingest, null), modbus);

        Assert.Equal(2, _readings.Readings.Count);
        Assert.All(_readings.Readings, r =>
        {
            Assert.Equal(at, r.Timestamp);
            Assert.Equal(4, r.PiecesProduced);
            Assert.Equal(1, r.RejectedPieces);
            Assert.True(r.IsRunning);
        });
        Assert.Equal(2, _broadcaster.Broadcasts.Count);
        Assert.Empty(_deadLetters.Letters);
    }

    [Fact]
    public async Task Unknown_address_is_dead_lettered_at_the_adapter_stage()
    {
        PipelineOutcome outcome = await CreatePipeline().ProcessAsync(Messages.Json("plantwatch/PRESS-01/opcua", "{}"));

        Assert.Null(outcome.Protocol);
        Assert.Null(outcome.Route);
        DeadLetter letter = Assert.Single(_deadLetters.Letters);
        Assert.Equal(DeadLetterStages.Adapter, letter.Stage);
        Assert.Equal("plantwatch/PRESS-01/opcua", letter.Address);
        Assert.Empty(_readings.Readings);
    }

    [Fact]
    public async Task Undecodable_payload_is_dead_lettered_with_the_protocol_name()
    {
        PipelineOutcome outcome = await CreatePipeline().ProcessAsync(
            Messages.Raw("plantwatch/PACK-03/modbus", [0x01, 0x83, 0x04]));

        Assert.Equal("modbus-registers", outcome.Protocol);
        Assert.Null(outcome.Route);
        DeadLetter letter = Assert.Single(_deadLetters.Letters);
        Assert.Equal(DeadLetterStages.Adapter, letter.Stage);
        Assert.StartsWith("[modbus-registers]", letter.Reason);
        Assert.Contains("server device failure", letter.Reason);
        Assert.Empty(_readings.Readings);
    }

    [Fact]
    public async Task Malformed_json_does_not_throw_and_is_dead_lettered()
    {
        PipelineOutcome outcome = await CreatePipeline().ProcessAsync(
            Messages.Json("plantwatch/PRESS-01/telemetry", "{oops"));

        Assert.NotNull(outcome.Error);
        Assert.Single(_deadLetters.Letters);
        Assert.Empty(_broadcaster.Broadcasts);
    }

    [Fact]
    public async Task Unknown_machine_is_auto_registered_by_default()
    {
        TelemetryPipeline pipeline = CreatePipeline(new IngestionSettings(true, 45));

        await pipeline.ProcessAsync(Messages.Raw(
            "plantwatch/NEW-09/modbus",
            Messages.ModbusFrame(1, Messages.Sample(0, 1, 0, running: true))));

        Machine machine = Assert.Single(_machines.Machines);
        Assert.Equal("NEW-09", machine.Code);
        Assert.Equal(45, machine.IdealCycleSeconds);
        Assert.Equal(machine.Id, Assert.Single(_readings.Readings).MachineId);
        Assert.Equal("NEW-09", Assert.Single(_broadcaster.Broadcasts).MachineCode);
    }

    [Fact]
    public async Task Unknown_machine_is_dead_lettered_when_auto_registration_is_off()
    {
        TelemetryPipeline pipeline = CreatePipeline(new IngestionSettings(AutoRegisterUnknownMachines: false));

        PipelineOutcome outcome = await pipeline.ProcessAsync(Messages.Json(
            "plantwatch/GHOST-01/telemetry", """{"piecesProduced":1}"""));

        Assert.Equal(TelemetryRoutes.Ingest, outcome.Route);
        Assert.Empty(_machines.Machines);
        Assert.Empty(_readings.Readings);
        Assert.Empty(_broadcaster.Broadcasts);
        DeadLetter letter = Assert.Single(_deadLetters.Letters);
        Assert.Equal(DeadLetterStages.Ingestion, letter.Stage);
        Assert.Contains("GHOST-01", letter.Reason);
    }
}
