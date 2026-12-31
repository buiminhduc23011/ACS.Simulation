using System.Text.Json;
using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Publish state/visualization VDA5050, gộp bản tin tức thời trùng trong 750ms.</summary>
public sealed class StatePublisher
{
    private static readonly TimeSpan ImmediateDedupeWindow = TimeSpan.FromMilliseconds(750);

    private readonly IMqttClient _mqttClient;
    private readonly string _stateTopic;
    private readonly string _visualizationTopic;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<int> _nextHeaderId;
    private readonly Action<Vda5050State>? _onStateValidated;

    private DateTime _lastStatePublishAt = DateTime.MinValue;
    private string _lastStatePublishKey = string.Empty;

    public string? LastPublishedStateJson { get; private set; }

    public StatePublisher(
        IMqttClient mqttClient,
        string stateTopic,
        string visualizationTopic,
        ILogger logger,
        TimeProvider timeProvider,
        Func<int> nextHeaderId,
        Action<Vda5050State>? onStateValidated = null)
    {
        _mqttClient = mqttClient;
        _stateTopic = stateTopic;
        _visualizationTopic = visualizationTopic;
        _logger = logger;
        _timeProvider = timeProvider;
        _nextHeaderId = nextHeaderId;
        _onStateValidated = onStateValidated;
    }

    public async Task<bool> PublishStateAsync(Vda5050State state, bool immediate)
    {
        if (!_mqttClient.IsConnected) return false;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var publishKey = StateSnapshotBuilder.BuildPublishKey(state);
        if (immediate && now - _lastStatePublishAt < ImmediateDedupeWindow && publishKey == _lastStatePublishKey)
            return false;

        try
        {
            state.HeaderId = _nextHeaderId();
            state.Timestamp = now.ToString("o");
            try { _onStateValidated?.Invoke(state); } catch { /* self-check không được chặn publish */ }

            var json = JsonSerializer.Serialize(state);
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(_stateTopic)
                .WithPayload(json)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.ExactlyOnce)
                .Build();

            await _mqttClient.PublishAsync(message);

            LastPublishedStateJson = json;
            _lastStatePublishAt = _timeProvider.GetUtcNow().UtcDateTime;
            _lastStatePublishKey = publishKey;
            return true;
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish state on {Topic}", _stateTopic);
            return false;
        }
    }

    public async Task PublishVisualizationAsync(Vda5050Visualization visualization)
    {
        if (!_mqttClient.IsConnected) return;

        try
        {
            visualization.HeaderId = _nextHeaderId();
            visualization.Timestamp = _timeProvider.GetUtcNow().UtcDateTime;

            var json = JsonSerializer.Serialize(visualization);
            var message = new MqttApplicationMessageBuilder()
                .WithTopic(_visualizationTopic)
                .WithPayload(json)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();

            await _mqttClient.PublishAsync(message);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish visualization on {Topic}", _visualizationTopic);
        }
    }
}
