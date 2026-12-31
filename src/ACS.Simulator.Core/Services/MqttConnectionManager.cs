using System.Text;
using System.Text.Json;
using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Client;
using MQTTnet.Protocol;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Quản lý kết nối MQTT: connect/subscribe/disconnect và auto-reconnect backoff.</summary>
public sealed class MqttConnectionManager : IDisposable
{
    private static readonly TimeSpan InitialBackoff = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxBackoff = TimeSpan.FromSeconds(30);

    private readonly IMqttClient _mqttClient;
    private readonly AgvConfiguration _config;
    private readonly MqttBrokerConfig _mqttConfig;
    private readonly ILogger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<int> _nextHeaderId;
    private readonly Func<MqttApplicationMessageReceivedEventArgs, Task> _onMessageReceived;
    private readonly Func<bool> _isRunning;

    private readonly SemaphoreSlim _connectLock = new(1, 1);
    private readonly object _reconnectLock = new();

    private string OrderTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/order";
    private string InstantActionsTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/instantActions";
    private string NotificationsTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/notifications";
    private string ConnectionTopic => $"uagv/v2/{_config.Manufacturer}/{_config.SerialNumber}/connection";

    private bool _mqttHandlerAttached;
    private bool _intentionalDisconnect;
    private bool _disposed;
    private CancellationTokenSource? _reconnectCts;
    private Task? _reconnectTask;

    public MqttConnectionManager(
        IMqttClient mqttClient,
        AgvConfiguration config,
        MqttBrokerConfig mqttConfig,
        ILogger logger,
        TimeProvider timeProvider,
        Func<int> nextHeaderId,
        Func<MqttApplicationMessageReceivedEventArgs, Task> onMessageReceived,
        Func<bool> isRunning)
    {
        _mqttClient = mqttClient;
        _config = config;
        _mqttConfig = mqttConfig;
        _logger = logger;
        _timeProvider = timeProvider;
        _nextHeaderId = nextHeaderId;
        _onMessageReceived = onMessageReceived;
        _isRunning = isRunning;
    }

    public async Task ConnectAsync()
    {
        CancelReconnectLoop();
        await ConnectInternalAsync();
    }

    private async Task ConnectInternalAsync()
    {
        if (_mqttClient.IsConnected) return;

        await _connectLock.WaitAsync();
        try
        {
            if (_mqttClient.IsConnected) return;

            _intentionalDisconnect = false;
            AttachHandlers();

            var lastWillPayload = JsonSerializer.Serialize(new Vda5050Connection
            {
                HeaderId = 0,
                Timestamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("o"),
                Version = "2.0.0",
                Manufacturer = _config.Manufacturer,
                SerialNumber = _config.SerialNumber,
                ConnectionState = VDA5050ConnectionState.ConnectionBroken
            });

            var options = new MqttClientOptionsBuilder()
                .WithTcpServer(_mqttConfig.Address, _mqttConfig.Port)
                .WithClientId($"AGV_{_config.MacAddress.Replace(":", "")}")
                .WithCleanSession()
                .WithWillTopic(ConnectionTopic)
                .WithWillPayload(Encoding.UTF8.GetBytes(lastWillPayload))
                .WithWillRetain(true)
                .WithWillQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();

            await _mqttClient.ConnectAsync(options);
            _logger.LogInformation("AGV {SerialNumber} connected to MQTT broker at {Broker}:{Port}",
                _config.SerialNumber, _mqttConfig.Address, _mqttConfig.Port);

            await SubscribeAllAsync();
            await PublishConnectionStateAsync(VDA5050ConnectionState.Online);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to connect AGV {SerialNumber} to MQTT broker", _config.SerialNumber);
            throw;
        }
        finally
        {
            _connectLock.Release();
        }
    }

    public async Task DisconnectAsync()
    {
        _intentionalDisconnect = true;
        CancelReconnectLoop();
        await WaitReconnectTaskStopAsync(TimeSpan.FromSeconds(2));

        if (_mqttClient.IsConnected)
        {
            await PublishConnectionStateAsync(VDA5050ConnectionState.Offline);
            await _mqttClient.DisconnectAsync();
            _logger.LogInformation("AGV {SerialNumber} disconnected from MQTT broker", _config.SerialNumber);
        }

        DetachHandlers();
    }

    /// <summary>Ngắt MQTT tạm thời rồi tự kết nối lại sau durationMs (mô phỏng mất mạng).</summary>
    public async Task TriggerDisconnectAsync(int durationMs)
    {
        if (!_mqttClient.IsConnected) return;

        _logger.LogWarning("AGV {SerialNumber} temporary disconnect triggered ({Duration}ms)",
            _config.SerialNumber, durationMs);

        _intentionalDisconnect = true;
        CancelReconnectLoop();
        await WaitReconnectTaskStopAsync(TimeSpan.FromSeconds(2));

        try
        {
            await _mqttClient.DisconnectAsync();
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "AGV {SerialNumber} forced disconnect failed", _config.SerialNumber);
        }

        var cts = new CancellationTokenSource();
        lock (_reconnectLock)
        {
            _reconnectCts = cts;
            _reconnectTask = Task.Run(() => TimedReconnectAsync(durationMs, cts.Token));
        }
    }

    private async Task TimedReconnectAsync(int durationMs, CancellationToken ct)
    {
        try
        {
            if (durationMs > 0)
                await Task.Delay(TimeSpan.FromMilliseconds(durationMs), _timeProvider, ct);

            if (ct.IsCancellationRequested || _disposed || !_isRunning()) return;
            _intentionalDisconnect = false;
            await ReconnectWithBackoffAsync(TimeSpan.Zero, ct);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "AGV {SerialNumber} failed to reconnect after disconnect", _config.SerialNumber);
        }
    }

    private Task OnDisconnected(MqttClientDisconnectedEventArgs args)
    {
        if (_disposed || _intentionalDisconnect) return Task.CompletedTask;
        if (!_isRunning()) return Task.CompletedTask;

        _logger.LogWarning("AGV {SerialNumber} MQTT connection lost ({Reason}); scheduling reconnect",
            _config.SerialNumber, args.Reason);
        ScheduleAutoReconnect();
        return Task.CompletedTask;
    }

    private void ScheduleAutoReconnect()
    {
        lock (_reconnectLock)
        {
            if (_disposed || _intentionalDisconnect || !_isRunning()) return;
            if (_reconnectTask is { IsCompleted: false }) return;

            _reconnectCts?.Dispose();
            var cts = new CancellationTokenSource();
            _reconnectCts = cts;
            // Không chặn MQTT callback: reconnect chạy nền.
            _reconnectTask = Task.Run(() => ReconnectWithBackoffAsync(InitialBackoff, cts.Token));
        }
    }

    private async Task ReconnectWithBackoffAsync(TimeSpan initialDelay, CancellationToken ct)
    {
        var delay = initialDelay;
        while (!ct.IsCancellationRequested && !_disposed && _isRunning())
        {
            if (delay > TimeSpan.Zero)
            {
                try { await Task.Delay(delay, _timeProvider, ct); }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { return; }
            }

            if (ct.IsCancellationRequested || _disposed || !_isRunning()) return;

            try
            {
                await ConnectInternalAsync();
                _logger.LogInformation("AGV {SerialNumber} reconnected and published ONLINE", _config.SerialNumber);
                return;
            }
            catch (Exception ex)
            {
                _logger.LogDebug(ex, "AGV {SerialNumber} reconnect attempt failed; retrying in {Delay}s",
                    _config.SerialNumber, delay.TotalSeconds);
            }

            delay = delay <= TimeSpan.Zero
                ? InitialBackoff
                : TimeSpan.FromSeconds(Math.Min(MaxBackoff.TotalSeconds, delay.TotalSeconds * 2));
        }
    }

    private async Task SubscribeAllAsync()
    {
        foreach (var topic in new[] { OrderTopic, InstantActionsTopic, NotificationsTopic })
        {
            await _mqttClient.SubscribeAsync(new MqttTopicFilterBuilder()
                .WithTopic(topic)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.ExactlyOnce)
                .Build());
            _logger.LogInformation("AGV {SerialNumber} subscribed to topic: {Topic}", _config.SerialNumber, topic);
        }
    }

    private async Task PublishConnectionStateAsync(string state)
    {
        try
        {
            var payload = JsonSerializer.Serialize(new Vda5050Connection
            {
                HeaderId = _nextHeaderId(),
                Timestamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("o"),
                Version = "2.0.0",
                Manufacturer = _config.Manufacturer,
                SerialNumber = _config.SerialNumber,
                ConnectionState = state
            });

            var message = new MqttApplicationMessageBuilder()
                .WithTopic(ConnectionTopic)
                .WithPayload(Encoding.UTF8.GetBytes(payload))
                .WithRetainFlag(true)
                .WithQualityOfServiceLevel(MqttQualityOfServiceLevel.AtLeastOnce)
                .Build();

            await _mqttClient.PublishAsync(message);
            _logger.LogInformation("AGV {SerialNumber} published connection state: {State}", _config.SerialNumber, state);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to publish connection state for AGV {SerialNumber}", _config.SerialNumber);
        }
    }

    private void AttachHandlers()
    {
        if (_mqttHandlerAttached) return;
        _mqttClient.ApplicationMessageReceivedAsync += _onMessageReceived;
        _mqttClient.DisconnectedAsync += OnDisconnected;
        _mqttHandlerAttached = true;
    }

    private void DetachHandlers()
    {
        if (!_mqttHandlerAttached) return;
        _mqttClient.ApplicationMessageReceivedAsync -= _onMessageReceived;
        _mqttClient.DisconnectedAsync -= OnDisconnected;
        _mqttHandlerAttached = false;
    }

    private void CancelReconnectLoop()
    {
        lock (_reconnectLock)
        {
            try { _reconnectCts?.Cancel(); } catch (ObjectDisposedException) { }
            _reconnectCts?.Dispose();
            _reconnectCts = null;
        }
    }

    private async Task WaitReconnectTaskStopAsync(TimeSpan timeout)
    {
        Task? task;
        lock (_reconnectLock) task = _reconnectTask;
        if (task is not { IsCompleted: false }) return;
        try { await task.WaitAsync(timeout); }
        catch (TimeoutException) { _logger.LogWarning("AGV {SerialNumber} reconnect loop stop timeout", _config.SerialNumber); }
        catch (OperationCanceledException) { }
        lock (_reconnectLock)
        {
            if (ReferenceEquals(_reconnectTask, task)) _reconnectTask = null;
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _intentionalDisconnect = true;
        CancelReconnectLoop();
        DetachHandlers();
        _connectLock.Dispose();
    }
}
