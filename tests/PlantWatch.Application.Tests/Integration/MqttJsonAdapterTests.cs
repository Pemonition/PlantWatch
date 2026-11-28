using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Adapters;

namespace PlantWatch.Application.Tests.Integration;

public class MqttJsonAdapterTests
{
    private readonly MqttJsonAdapter _adapter = new(new TelemetryMessageTranslator());

    [Theory]
    [InlineData("plantwatch/PRESS-01/telemetry", true)]
    [InlineData("plantwatch/PRESS-01/modbus", false)]
    [InlineData("plantwatch/telemetry", false)]
    [InlineData("other/PRESS-01/telemetry", false)]
    [InlineData("plantwatch/PRESS-01/telemetry/v2", false)]
    public void Handles_only_the_json_telemetry_channel(string topic, bool expected)
    {
        Assert.Equal(expected, _adapter.CanHandle(Messages.Json(topic, "{}")));
    }

    [Fact]
    public void Translates_the_adr_0004_example_into_the_canonical_model()
    {
        AdapterResult result = _adapter.Adapt(Messages.Json(
            "plantwatch/PRESS-01/telemetry",
            """{"machineCode":"PRESS-01","timestamp":"2026-10-01T12:00:05Z","piecesProduced":4,"rejectedPieces":1,"isRunning":true}"""));

        Assert.True(result.IsSuccess);
        Assert.Equal(
            new CanonicalTelemetry("PRESS-01", new DateTimeOffset(2026, 10, 1, 12, 0, 5, TimeSpan.Zero), 4, 1, true, "mqtt-json"),
            result.Message);
    }

    [Fact]
    public void Topic_machine_code_wins_over_the_body()
    {
        AdapterResult result = _adapter.Adapt(Messages.Json(
            "plantwatch/LATHE-02/telemetry",
            """{"machineCode":"PRESS-01","piecesProduced":1,"isRunning":true}"""));

        Assert.Equal("LATHE-02", result.Message!.MachineCode);
    }

    [Fact]
    public void Missing_timestamp_falls_back_to_receipt_time()
    {
        AdapterResult result = _adapter.Adapt(Messages.Json("plantwatch/PRESS-01/telemetry", """{"piecesProduced":1}"""));

        Assert.Equal(Messages.ReceivedAt, result.Message!.Timestamp);
    }

    [Fact]
    public void Offset_timestamps_are_normalised_to_utc()
    {
        AdapterResult result = _adapter.Adapt(Messages.Json(
            "plantwatch/PRESS-01/telemetry",
            """{"timestamp":"2026-10-01T09:00:05-03:00"}"""));

        Assert.Equal(TimeSpan.Zero, result.Message!.Timestamp.Offset);
        Assert.Equal(new DateTimeOffset(2026, 10, 1, 12, 0, 5, TimeSpan.Zero), result.Message.Timestamp);
    }

    [Theory]
    [InlineData(-3, 0, 0, 0)]
    [InlineData(5, 9, 5, 5)]
    [InlineData(5, -1, 5, 0)]
    public void Counters_are_clamped(int pieces, int rejects, int expectedPieces, int expectedRejects)
    {
        AdapterResult result = _adapter.Adapt(Messages.Json(
            "plantwatch/PRESS-01/telemetry",
            $$"""{"piecesProduced":{{pieces}},"rejectedPieces":{{rejects}}}"""));

        Assert.Equal(expectedPieces, result.Message!.PiecesProduced);
        Assert.Equal(expectedRejects, result.Message.RejectedPieces);
    }

    [Fact]
    public void Unknown_fields_are_ignored()
    {
        AdapterResult result = _adapter.Adapt(Messages.Json(
            "plantwatch/PRESS-01/telemetry",
            """{"piecesProduced":2,"firmware":"1.4.2","temperatureC":61.5}"""));

        Assert.True(result.IsSuccess);
        Assert.Equal(2, result.Message!.PiecesProduced);
    }

    [Theory]
    [InlineData("{not json")]
    [InlineData("null")]
    [InlineData("")]
    public void Malformed_payloads_fail_without_throwing(string payload)
    {
        AdapterResult result = _adapter.Adapt(Messages.Json("plantwatch/PRESS-01/telemetry", payload));

        Assert.False(result.IsSuccess);
        Assert.False(string.IsNullOrWhiteSpace(result.Error));
    }
}
