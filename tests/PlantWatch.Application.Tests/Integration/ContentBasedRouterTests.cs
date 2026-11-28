using PlantWatch.Application.Integration;
using PlantWatch.Application.Integration.Routing;

namespace PlantWatch.Application.Tests.Integration;

public class ContentBasedRouterTests
{
    private static CanonicalTelemetry Sample(string code = "PRESS-01", int pieces = 4, bool running = true, string protocol = "mqtt-json") =>
        new(code, Messages.ReceivedAt, pieces, 0, running, protocol);

    [Fact]
    public async Task First_matching_rule_wins()
    {
        RecordingHandler stopped = new();
        RecordingHandler idle = new();
        RecordingHandler fallback = new();

        ContentBasedRouter router = new(
            [
                new RouteRule("stopped", "Machine not running.", m => !m.IsRunning, stopped),
                new RouteRule("idle", "No output.", m => m.PiecesProduced == 0, idle)
            ],
            fallback);

        // Matches both rules: the first in table order must take it.
        RouteRule route = await router.RouteAsync(Sample(pieces: 0, running: false), "addr");

        Assert.Equal("stopped", route.Name);
        Assert.Single(stopped.Received);
        Assert.Empty(idle.Received);
        Assert.Empty(fallback.Received);
    }

    [Fact]
    public async Task Unmatched_messages_go_to_the_fallback_so_nothing_is_dropped()
    {
        RecordingHandler fallback = new();
        ContentBasedRouter router = new(
            [new RouteRule("stopped", "Machine not running.", m => !m.IsRunning, new RecordingHandler())],
            fallback,
            "ingest");

        RouteRule route = await router.RouteAsync(Sample(), "plantwatch/PRESS-01/telemetry");

        Assert.Equal("ingest", route.Name);
        RoutedMessage delivered = Assert.Single(fallback.Received);
        Assert.Equal("plantwatch/PRESS-01/telemetry", delivered.Address);
        Assert.Equal(route, delivered.Route);
    }

    [Fact]
    public void Rules_see_only_canonical_content_so_one_rule_covers_every_protocol()
    {
        ContentBasedRouter router = new(
            [new RouteRule("stopped", "Machine not running.", m => !m.IsRunning, new RecordingHandler())],
            new RecordingHandler());

        Assert.Equal("stopped", router.Select(Sample(running: false, protocol: "mqtt-json")).Name);
        Assert.Equal("stopped", router.Select(Sample(running: false, protocol: "modbus-registers")).Name);
    }

    [Fact]
    public void Duplicate_route_names_are_rejected_at_construction()
    {
        RecordingHandler h = new();

        Assert.Throws<ArgumentException>(() => new ContentBasedRouter(
            [new RouteRule("a", "", _ => true, h), new RouteRule("a", "", _ => false, h)],
            h));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Default_table_dead_letters_messages_without_a_machine_code(string code)
    {
        RecordingHandler ingestion = new();
        InMemoryDeadLetterChannel deadLetters = new();
        ContentBasedRouter router = TelemetryRoutes.CreateDefault(ingestion, deadLetters);

        RouteRule route = await router.RouteAsync(Sample(code: code), "some/address");

        Assert.Equal(TelemetryRoutes.MissingMachineCode, route.Name);
        Assert.Empty(ingestion.Received);
        DeadLetter letter = Assert.Single(deadLetters.Letters);
        Assert.Equal(DeadLetterStages.Routing, letter.Stage);
        Assert.Contains(TelemetryRoutes.MissingMachineCode, letter.Reason);
        Assert.NotNull(letter.Message);
    }

    [Fact]
    public async Task Default_table_ingests_identified_messages()
    {
        RecordingHandler ingestion = new();
        InMemoryDeadLetterChannel deadLetters = new();
        ContentBasedRouter router = TelemetryRoutes.CreateDefault(ingestion, deadLetters);

        RouteRule route = await router.RouteAsync(Sample(), "plantwatch/PRESS-01/telemetry");

        Assert.Equal(TelemetryRoutes.Ingest, route.Name);
        Assert.Single(ingestion.Received);
        Assert.Empty(deadLetters.Letters);
    }
}
