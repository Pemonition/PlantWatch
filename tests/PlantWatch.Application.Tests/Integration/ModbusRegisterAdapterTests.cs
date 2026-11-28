using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Adapters;

namespace PlantWatch.Application.Tests.Integration;

public class ModbusRegisterAdapterTests
{
    private const string Topic = "plantwatch/PACK-03/modbus";

    // 2026-10-01T12:00:05Z
    private const uint Epoch = 1_790_856_005;

    private readonly ModbusRegisterAdapter _adapter = new(new ModbusFrameTranslator());

    [Theory]
    [InlineData("plantwatch/PACK-03/modbus", true)]
    [InlineData("plantwatch/PACK-03/telemetry", false)]
    [InlineData("plantwatch/modbus", false)]
    public void Handles_only_the_modbus_channel(string topic, bool expected)
    {
        Assert.Equal(expected, _adapter.CanHandle(Messages.Raw(topic, [])));
    }

    [Fact]
    public void Translates_a_register_frame_into_the_canonical_model()
    {
        byte[] frame = Messages.ModbusFrame(7, Messages.Sample(Epoch, pieces: 12, rejects: 1, running: true));

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, frame));

        Assert.True(result.IsSuccess, result.Error);
        Assert.Equal(
            new CanonicalTelemetry("PACK-03", DateTimeOffset.FromUnixTimeSeconds(Epoch), 12, 1, true, "modbus-registers"),
            result.Message);
    }

    [Fact]
    public void Decodes_big_endian_registers()
    {
        byte[] payload = [0x01, 0x03, 0x04, 0x12, 0x34, 0xAB, 0xCD];

        Assert.True(ModbusRegisterAdapter.TryDecode(payload, out ModbusRegisterFrame? frame, out _));
        Assert.Equal(1, frame!.UnitId);
        Assert.Equal([(ushort)0x1234, (ushort)0xABCD], frame.Registers);
    }

    [Fact]
    public void Status_bit_zero_drives_is_running_and_other_bits_are_ignored()
    {
        ushort[] registers = Messages.Sample(Epoch, 0, 0, running: false);
        registers[ModbusRegisterMap.Status] = 0b1111_1110;

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, Messages.ModbusFrame(1, registers)));

        Assert.False(result.Message!.IsRunning);
    }

    [Fact]
    public void Zero_timestamp_means_no_device_clock_and_uses_receipt_time()
    {
        byte[] frame = Messages.ModbusFrame(1, Messages.Sample(0, 3, 0, running: true));

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, frame));

        Assert.Equal(Messages.ReceivedAt, result.Message!.Timestamp);
    }

    [Fact]
    public void Rejects_are_clamped_to_pieces_produced()
    {
        byte[] frame = Messages.ModbusFrame(1, Messages.Sample(Epoch, pieces: 2, rejects: 9, running: true));

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, frame));

        Assert.Equal(2, result.Message!.RejectedPieces);
    }

    [Fact]
    public void Extra_registers_beyond_the_map_are_tolerated()
    {
        ushort[] registers = [.. Messages.Sample(Epoch, 4, 0, true), 999, 1000];

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, Messages.ModbusFrame(1, registers)));

        Assert.True(result.IsSuccess);
        Assert.Equal(4, result.Message!.PiecesProduced);
    }

    [Fact]
    public void Exception_response_fails_with_the_modbus_exception_name()
    {
        byte[] payload = [0x05, 0x83, 0x02];

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, payload));

        Assert.False(result.IsSuccess);
        Assert.Contains("0x02", result.Error);
        Assert.Contains("illegal data address", result.Error);
        Assert.Contains("Unit 5", result.Error);
    }

    [Theory]
    [InlineData(new byte[] { 0x01 }, "too short")]
    [InlineData(new byte[] { 0x01, 0x04, 0x02, 0x00, 0x01 }, "Unsupported function code 0x04")]
    [InlineData(new byte[] { 0x01, 0x03 }, "no byte count")]
    [InlineData(new byte[] { 0x01, 0x03, 0x03, 0x00, 0x01, 0x02 }, "odd")]
    [InlineData(new byte[] { 0x01, 0x03, 0x04, 0x00, 0x01 }, "carries 2")]
    public void Malformed_frames_fail_with_a_specific_reason(byte[] payload, string expectedReason)
    {
        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, payload));

        Assert.False(result.IsSuccess);
        Assert.Contains(expectedReason, result.Error);
    }

    [Fact]
    public void Frames_shorter_than_the_register_map_fail()
    {
        byte[] frame = Messages.ModbusFrame(1, 0, 0, 4);

        AdapterResult result = _adapter.Adapt(Messages.Raw(Topic, frame));

        Assert.False(result.IsSuccess);
        Assert.Contains("needs 5", result.Error);
    }
}
