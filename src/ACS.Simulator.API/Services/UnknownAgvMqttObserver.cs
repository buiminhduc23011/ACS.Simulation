using System.Text;
using System.Text.Json;
using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace ACS.Simulator.API.Services;

/// <summary>
/// Subscribe wildcard uagv/v2/+/+/(order|instantActions) để bắt ACS gửi lệnh cho serial
/// không có trong simulator fleet (các AGV ảo không subscribe các topic đó nên nguồn per-AGV không thấy).
/// </summary>
public sealed class UnknownAgvMqttObserver : BackgroundService
{
    private static readonly TimeSpan DedupeWindow = TimeSpan.FromSeconds(60);
    private readonly SimulatorService _sim;
    private readonly ConformanceFindingStore _store;
    private readonly SimulatorConfig _config;
    private readonly ILogger<UnknownAgvMqttObserver> _logger;
    private readonly Dictionary<string, DateTime> _reportedAt = new(StringComparer.Ordinal);

    public UnknownAgvMqttObserver(
        SimulatorService sim,
        ConformanceFindingStore store,
        SimulatorConfig config,
        ILogger<UnknownAgvMqttObserver> logger)
    {
        _sim = sim;
        _store = store;
        _config = config;
        _logger = logger;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var client = new MqttFactory().CreateMqttClient();
                client.ApplicationMessageReceivedAsync += OnMessageAsync;

                var options = new MqttClientOptionsBuilder()
                    .WithTcpServer(_config.MqttHost, _config.MqttPort)
                    .WithClientId($"sim-conformance-observer-{Guid.NewGuid():N}")
                    .WithCleanSession()
                    .Build();

                await client.ConnectAsync(options, stoppingToken);
                var subscribeOptions = new MqttClientSubscribeOptionsBuilder()
                    .WithTopicFilter(f => f
                        .WithTopic("uagv/v2/+/+/order")
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .WithTopicFilter(f => f
                        .WithTopic("uagv/v2/+/+/instantActions")
                        .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce))
                    .Build();
                await client.SubscribeAsync(subscribeOptions, stoppingToken);
                _logger.LogInformation("[Conformance] Unknown-AGV observer subscribed on {Host}:{Port}",
                    _config.MqttHost, _config.MqttPort);

                while (!stoppingToken.IsCancellationRequested && client.IsConnected)
                    await Task.Delay(TimeSpan.FromSeconds(5), stoppingToken);

                try
                {
                    if (client.IsConnected) await client.DisconnectAsync();
                }
                catch { /* ignore */ }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "[Conformance] Unknown-AGV observer MQTT error");
            }

            try
            {
                await Task.Delay(TimeSpan.FromSeconds(10), stoppingToken);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private Task OnMessageAsync(MqttApplicationMessageReceivedEventArgs e)
    {
        try
        {
            var topic = e.ApplicationMessage.Topic;
            var segments = topic.Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (segments.Length < 5 || !string.Equals(segments[0], "uagv", StringComparison.Ordinal))
                return Task.CompletedTask;

            var manufacturer = segments[2];
            var serial = segments[3];
            var topicType = segments[4];
            if (!string.Equals(topicType, "order", StringComparison.Ordinal) &&
                !string.Equals(topicType, "instantActions", StringComparison.Ordinal))
                return Task.CompletedTask;

            var known = false;
            foreach (var agv in _sim.GetAll())
            {
                if (string.Equals(agv.SerialNumber, serial, StringComparison.OrdinalIgnoreCase))
                {
                    known = true;
                    break;
                }
            }
            if (known) return Task.CompletedTask;

            var payload = Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment.ToArray());
            var now = DateTime.UtcNow;
            var dedupeKey = $"{manufacturer}/{serial}/{topicType}";
            lock (_reportedAt)
            {
                if (_reportedAt.TryGetValue(dedupeKey, out var last) && now - last < DedupeWindow)
                    return Task.CompletedTask;
                _reportedAt[dedupeKey] = now;
            }

            string? orderId = null;
            int? orderUpdateId = null;
            try
            {
                using var doc = JsonDocument.Parse(payload);
                if (doc.RootElement.ValueKind == JsonValueKind.Object)
                {
                    if (doc.RootElement.TryGetProperty("orderId", out var oid) &&
                        oid.ValueKind == JsonValueKind.String)
                        orderId = oid.GetString();
                    if (doc.RootElement.TryGetProperty("orderUpdateId", out var ouid) &&
                        ouid.TryGetInt32(out var uid))
                        orderUpdateId = uid;
                }
            }
            catch (JsonException)
            {
                // vẫn báo unknown AGV dù payload lỗi
            }

            var finding = new ConformanceFinding
            {
                RuleId = "ACS-UNKNOWN-AGV",
                Severity = "WARNING",
                Message = $"ACS gửi {topicType} tới AGV '{serial}' (manufacturer={manufacturer}) không có trong simulator fleet",
                OrderId = orderId,
                OrderUpdateId = orderUpdateId,
                Expected = "serial thuộc fleet simulator",
                Actual = topic,
                ObservedAtUtc = now
            };
            var incidentId = Guid.NewGuid().ToString("N")[..12];
            var incident = new ConformanceIncidentContext(
                incidentId,
                now,
                new ConformanceIncidentPayload(now.ToString("o"), topicType, topic, payload, false,
                    $"Unknown AGV serial '{serial}'"),
                null,
                null, null, null, null, null);
            _store.Add(serial, serial, finding, incident);
        }
        catch (Exception ex)
        {
            _logger.LogDebug(ex, "[Conformance] Unknown-AGV observer message handling failed");
        }

        return Task.CompletedTask;
    }
}
