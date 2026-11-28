using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Adapters;
using PlantWatch.Simulator;

namespace PlantWatch.Application.Tests.Integration;

/// <summary>
/// The simulator deliberately keeps its own copy of the wire formats (ADR 0004, ADR 0006).
/// These tests are what notices if the two copies drift apart.
/// </summary>
public class SimulatorContractTests
{
    [Fact]
    public void Simulator_modbus_frames_decode_to_the_sample_they_encode()
    {
        TelemetrySample sample = new("PACK-03", new DateTimeOffset(2026, 10, 1, 12, 0, 5, TimeSpan.Zero), 17, 2, true);
        ModbusRegisterAdapter adapter = new(new ModbusFrameTranslator());

        AdapterResult result = adapter.Adapt(new InboundMessage(
            "plantwatch/PACK-03/modbus",
            ModbusGatewayEncoder.Encode(sample, unitId: 3),
            Messages.ReceivedAt));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(
            new CanonicalTelemetry("PACK-03", sample.Timestamp, 17, 2, true, ModbusRegisterAdapter.ProtocolName),
            result.Message);
    }

    [Fact]
    public void Simulator_stopped_sample_decodes_as_not_running()
    {
        TelemetrySample sample = new("PACK-03", Messages.ReceivedAt, 0, 0, false);
        byte[] frame = ModbusGatewayEncoder.Encode(sample, unitId: 1);

        Assert.True(ModbusRegisterAdapter.TryDecode(frame, out ModbusRegisterFrame? decoded, out _));
        Assert.Equal(1, decoded!.UnitId);
        Assert.False(new ModbusFrameTranslator().Translate(decoded, "PACK-03", Messages.ReceivedAt).IsRunning);
    }
}
