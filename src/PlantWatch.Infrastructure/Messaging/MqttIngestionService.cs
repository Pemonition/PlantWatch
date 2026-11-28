using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MQTTnet;
using MQTTnet.Client;
using PlantWatch.Application.Integration;
using PlantWatch.Infrastructure.Options;

namespace PlantWatch.Infrastructure.Messaging;

/// <summary>
/// MQTT transport: subscribes to the telemetry topics and hands every delivery to the
/// <see cref="TelemetryPipeline"/>, which adapts, translates and routes it (ADR 0006).
/// </summary>
/// <remarks>
/// <para>
/// This is the one component that touches the outside world continuously, so it is written
/// to assume the outside world is unreliable: the broker restarts, a device sends malformed
/// JSON, a machine code arrives that nobody registered. Bad data is dead-lettered by the
/// pipeline; none of those may take the host down,
/// so the receive handler never lets an exception escape and the outer loop reconnects forever
/// until cancellation.
/// </para>
/// <para>
/// It runs inside the API host for v1 — see ADR 0002 for why, and for the conditions under
/// which it should be split into its own process.
/// </para>
/// </remarks>
public class MqttIngestionService : BackgroundService
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly MqttOptions _options;
    private readonly ILogger<MqttIngestionService> _logger;

    /// <summary>Creates the service.</summary>
    public MqttIngestionService(
        IServiceScopeFactory scopeFactory,
        IOptions<MqttOptions> options,
        ILogger<MqttIngestionService> logger)
    {
        _scopeFactory = scopeFactory;
        _options = options.Value;
        _logger = logger;
    }

    /// <inheritdoc />
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        MqttFactory factory = new();

        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                using IMqttClient client = factory.CreateMqttClient();
                client.ApplicationMessageReceivedAsync += OnMessageReceivedAsync;

                MqttClientOptionsBuilder builder = new MqttClientOptionsBuilder()
                    .WithTcpServer(_options.Host, _options.Port)
                    .WithClientId($"{_options.ClientId}-{Environment.MachineName}")
                    .WithCleanSession();

                if (!string.IsNullOrWhiteSpace(_options.Username))
                {
                    builder = builder.WithCredentials(_options.Username, _options.Password ?? string.Empty);
                }

                await client.ConnectAsync(builder.Build(), stoppingToken);

                MqttClientSubscribeOptionsBuilder subscribeBuilder = factory.CreateSubscribeOptionsBuilder();

                foreach (string filter in _options.AllTopicFilters())
                {
                    subscribeBuilder = subscribeBuilder.WithTopicFilter(f => f.WithTopic(filter));
                }

                MqttClientSubscribeOptions subscribeOptions = subscribeBuilder.Build();

                await client.SubscribeAsync(subscribeOptions, stoppingToken);

                _logger.LogInformation(
                    "Connected to MQTT broker {Host}:{Port}, subscribed to {Topics}",
                    _options.Host,
                    _options.Port,
                    string.Join(", ", _options.AllTopicFilters()));

                // Hold the connection open. The client raises events on its own threads;
                // this loop only watches for disconnection and cancellation.
                while (!stoppingToken.IsCancellationRequested && client.IsConnected)
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), stoppingToken);
                }

                if (client.IsConnected)
                {
                    await client.DisconnectAsync(cancellationToken: CancellationToken.None);
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogError(
                    ex,
                    "MQTT connection failed; retrying in {Delay}",
                    _options.ReconnectDelay);
            }

            if (stoppingToken.IsCancellationRequested)
            {
                break;
            }

            try
            {
                await Task.Delay(_options.ReconnectDelay, stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }

        _logger.LogInformation("MQTT ingestion stopped.");
    }

    private async Task OnMessageReceivedAsync(MqttApplicationMessageReceivedEventArgs args)
    {
        string topic = args.ApplicationMessage.Topic;

        try
        {
            // The transport's only job is to turn a broker delivery into an InboundMessage.
            // Decoding, translation and routing happen in the pipeline (ADR 0006), which does
            // not know MQTT exists.
            InboundMessage message = new(
                topic,
                args.ApplicationMessage.PayloadSegment.ToArray(),
                DateTimeOffset.UtcNow);

            // BackgroundService is a singleton; repositories and the DbContext are scoped.
            // A scope per message keeps the change tracker small and short-lived.
            using IServiceScope scope = _scopeFactory.CreateScope();
            TelemetryPipeline pipeline = scope.ServiceProvider.GetRequiredService<TelemetryPipeline>();

            await pipeline.ProcessAsync(message);
        }
        catch (Exception ex)
        {
            // An exception escaping here would tear down the MQTT client's receive loop and
            // silently stop all ingestion, so nothing is allowed past this point. Bad field data
            // never gets here (it is dead-lettered); this is for infrastructure failures.
            _logger.LogError(ex, "Failed to ingest telemetry on {Topic}", topic);
        }
    }
}
