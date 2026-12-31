using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;
using MQTTnet.Client;
using System.Text;
using System.Text.Json;

namespace ACS.Simulator.API.Core.Services;

/// <summary>
/// VirtualAgv — MQTT ingress: nhận order/instantActions/notifications và đẩy vào actor channel.
/// Kết nối/reconnect do MqttConnectionManager đảm nhiệm.
/// </summary>
public partial class VirtualAgv
{
    public Task ConnectAsync() => _mqttConnection.ConnectAsync();

    public Task DisconnectAsync() => _mqttConnection.DisconnectAsync();

    public Task TriggerDisconnectAsync(int durationMs) => _mqttConnection.TriggerDisconnectAsync(durationMs);

    private void EnqueueCommand(AgvCommand command)
    {
        if (!_commandChannel.Writer.TryWrite(command))
            _logger.LogWarning("AGV {SerialNumber} command queue is full; dropped {Command}",
                _config.SerialNumber, command.GetType().Name);
    }

    private async Task OnMessageReceived(MqttApplicationMessageReceivedEventArgs e)
    {
        try
        {
            var topic = e.ApplicationMessage.Topic;
            var payload = Encoding.UTF8.GetString(e.ApplicationMessage.PayloadSegment);

            if (topic == OrderTopic)
            {
                _logger.LogInformation("AGV {SerialNumber} received order on topic {Topic}",
                    _config.SerialNumber, topic);

                Vda5050Order? order;
                try
                {
                    order = JsonSerializer.Deserialize<Vda5050Order>(payload);
                }
                catch (JsonException ex)
                {
                    var parseFindings = _conformanceTracker.OnMalformedMessage(
                        "order", ex.Message, _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(parseFindings, "order");
                    RecordInboundMqttMessage("order", topic, payload, accepted: false,
                        note: $"Rejected: malformed JSON ({ex.Message})", findings: parseFindings);
                    return;
                }

                if (order != null)
                {
                    var conformanceFindings = _conformanceTracker.OnOrderMessage(
                        topic, order, _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(conformanceFindings, "order");

                    var ignoredManual = IsManualOperatingModeFromSnapshot();
                    var safetyActionSummary = string.Join(", ", (order.Nodes ?? [])
                        .SelectMany(node => node.Actions ?? [])
                        .Where(action => string.Equals(action.ActionType, AcsNodeActionType.DisableSafetyFront, StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(action.ActionType, AcsNodeActionType.DisableSafetyRear, StringComparison.OrdinalIgnoreCase))
                        .Select(action => action.ActionType));
                    var conformanceSummary = FormatConformanceSummary(conformanceFindings);
                    RecordInboundMqttMessage(
                        "order",
                        topic,
                        payload,
                        accepted: !ignoredManual,
                        note: (ignoredManual
                            ? $"Ignored: operatingMode=MANUAL (orderId={order.OrderId}, updateId={order.OrderUpdateId})"
                            : $"orderId={order.OrderId}, updateId={order.OrderUpdateId}, nodes={order.Nodes?.Count ?? 0}, edges={order.Edges?.Count ?? 0}" +
                              (string.IsNullOrWhiteSpace(safetyActionSummary)
                                  ? string.Empty
                                  : $", safety actions={safetyActionSummary}")) +
                              $", {conformanceSummary}",
                        findings: conformanceFindings);

                    if (ignoredManual)
                    {
                        return;
                    }

                    // Giả lập nghẽn mạng: inbound đã log ở trên, nhưng echo trong state
                    // chỉ xảy ra sau khi order vào actor. Delay ở đây không chặn callback.
                    var echoDelaySec = OrderEchoDelaySeconds;
                    if (echoDelaySec > 0)
                    {
                        _logger.LogInformation(
                            "AGV {SerialNumber} delaying order {OrderId} echo by {Delay:F1}s (network stall simulation)",
                            _config.SerialNumber, order.OrderId, echoDelaySec);
                        _ = DelayAndEnqueueOrderAsync(order, echoDelaySec);
                        return;
                    }

                    CancelActionForIncomingOrderIfReplacing(order);
                    EnqueueCommand(new ProcessOrderCmd(order));
                }
                else
                {
                    var nullFindings = _conformanceTracker.OnMalformedMessage(
                        "order", "Deserialize returned null", _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(nullFindings, "order");
                    RecordInboundMqttMessage("order", topic, payload, accepted: false,
                        note: "Deserialize returned null", findings: nullFindings);
                }
            }
            else if (topic == InstantActionsTopic)
            {
                _logger.LogInformation("AGV {SerialNumber} received instantActions on topic {Topic}",
                    _config.SerialNumber, topic);
                try
                {
                    var instantActions = JsonSerializer.Deserialize<Vda5050InstantActions>(payload);
                    if (instantActions?.Actions is not { Count: > 0 })
                    {
                        var emptyFindings = Vda5050ConformanceChecks.ValidateInstantActions(
                            instantActions, _timeProvider.GetUtcNow().UtcDateTime);
                        LogConformanceFindings(emptyFindings, "instantActions");
                        RecordInboundMqttMessage(
                            "instantActions",
                            topic,
                            payload,
                            accepted: false,
                            note: "Rejected: expected a non-empty actions array",
                            findings: emptyFindings);
                        _logger.LogError(
                            "AGV {SerialNumber} rejected instantActions payload on topic {Topic}: expected a non-empty actions array.",
                            _config.SerialNumber,
                            topic);
                        return;
                    }

                    var iaConformanceFindings = _conformanceTracker.OnInstantActionsMessage(
                        topic, instantActions, _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(iaConformanceFindings, "instantActions");

                    var actionSummary = string.Join(", ",
                        instantActions.Actions.Select(a => $"{a.ActionType}({a.ActionId})"));
                    RecordInboundMqttMessage(
                        "instantActions",
                        topic,
                        payload,
                        accepted: true,
                        note: actionSummary + ", " + FormatConformanceSummary(iaConformanceFindings),
                        findings: iaConformanceFindings);

                    // Chỉ cancelOrder và E-stop được hủy action đang chạy; startPause chỉ dừng movement.
                    var hasCancelOrder = false;
                    var hasStartPause = false;
                    var hasStopPause = false;
                    foreach (var action in instantActions.Actions)
                    {
                        if (action.ActionType == null) continue;
                        if (action.ActionType.Equals("cancelOrder", StringComparison.OrdinalIgnoreCase))
                            hasCancelOrder = true;
                        else if (action.ActionType.Equals("startPause", StringComparison.OrdinalIgnoreCase) ||
                                 action.ActionType.Equals("pause", StringComparison.OrdinalIgnoreCase))
                            hasStartPause = true;
                        else if (action.ActionType.Equals("stopPause", StringComparison.OrdinalIgnoreCase) ||
                                 action.ActionType.Equals("resume", StringComparison.OrdinalIgnoreCase))
                            hasStopPause = true;
                    }

                    if (hasCancelOrder) SafeCancelActionToken();
                    if (hasStartPause) _pauseLatched = true;
                    else if (hasStopPause) _pauseLatched = false;

                    EnqueueCommand(new ProcessInstantActionsCmd(instantActions));
                }
                catch (JsonException ex) when (PayloadUsesLegacyInstantActionsProperty(payload))
                {
                    var legacyFindings = _conformanceTracker.OnMalformedMessage(
                        "instantActions", "legacy instantActions body property; expected actions",
                        _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(legacyFindings, "instantActions");
                    RecordInboundMqttMessage(
                        "instantActions",
                        topic,
                        payload,
                        accepted: false,
                        note: "Rejected: legacy instantActions body property; expected actions",
                        findings: legacyFindings);
                    _logger.LogError(
                        ex,
                        "AGV {SerialNumber} rejected legacy instantActions body property on topic {Topic}; expected actions.",
                        _config.SerialNumber,
                        topic);
                }
                catch (JsonException ex)
                {
                    var malformedFindings = _conformanceTracker.OnMalformedMessage(
                        "instantActions", ex.Message, _timeProvider.GetUtcNow().UtcDateTime);
                    LogConformanceFindings(malformedFindings, "instantActions");
                    RecordInboundMqttMessage(
                        "instantActions",
                        topic,
                        payload,
                        accepted: false,
                        note: $"Rejected: malformed JSON ({ex.Message})",
                        findings: malformedFindings);
                    _logger.LogError(
                        ex,
                        "AGV {SerialNumber} rejected malformed instantActions payload on topic {Topic}.",
                        _config.SerialNumber,
                        topic);
                }
            }
            else if (topic == NotificationsTopic)
            {
                HandleNotificationMessage(topic, payload);
            }
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error processing message for AGV {SerialNumber}", _config.SerialNumber);
        }

        await Task.CompletedTask;
    }

    /// <summary>Handle ACS screen notification {type,msg,duration}: update the simulated display.</summary>
    private void HandleNotificationMessage(string topic, string payload)
    {
        _logger.LogInformation("AGV {SerialNumber} received notification on topic {Topic}",
            _config.SerialNumber, topic);
        try
        {
            using var document = JsonDocument.Parse(payload);
            var root = document.RootElement;
            var type = root.TryGetProperty("type", out var t) ? t.GetString() : null;
            var msg = root.TryGetProperty("msg", out var m) ? m.GetString() : null;
            var duration = root.TryGetProperty("duration", out var d) && d.TryGetInt32(out var v) ? v : 0;

            if (string.IsNullOrWhiteSpace(type))
            {
                RecordInboundMqttMessage("notifications", topic, payload, accepted: false,
                    note: "Rejected: missing type");
                return;
            }

            // CLEAR wipes the screen; other types hold until CLEAR or duration expiry.
            _activeNotification = string.Equals(type, "CLEAR", StringComparison.OrdinalIgnoreCase)
                ? null
                : new ScreenNotification(
                    type,
                    msg ?? string.Empty,
                    duration > 0 ? _timeProvider.GetUtcNow().UtcDateTime.AddSeconds(duration) : null);

            RecordInboundMqttMessage("notifications", topic, payload, accepted: true,
                note: $"type={type}, duration={duration}s");
        }
        catch (JsonException ex)
        {
            RecordInboundMqttMessage("notifications", topic, payload, accepted: false,
                note: $"Rejected: malformed JSON ({ex.Message})");
            _logger.LogError(ex, "AGV {SerialNumber} rejected malformed notifications payload.",
                _config.SerialNumber);
        }
    }

    private async Task DelayAndEnqueueOrderAsync(Vda5050Order order, double delaySeconds)
    {
        try
        {
            var token = _loopCts?.Token ?? CancellationToken.None;
            await Task.Delay(TimeSpan.FromSeconds(delaySeconds), _timeProvider, token);
            if (!_isRunning) return;
            CancelActionForIncomingOrderIfReplacing(order);
            EnqueueCommand(new ProcessOrderCmd(order));
        }
        catch (OperationCanceledException) { }
        catch (Exception ex)
        {
            _logger.LogError(ex, "{Serial} could not enqueue delayed order {OrderId}", _config.SerialNumber, order.OrderId);
        }
    }

    private void CancelActionForIncomingOrderIfReplacing(Vda5050Order incomingOrder)
    {
        var snapshot = _snapshot;
        var activeOrderId = snapshot?.OrderId;
        var isNewBaseOrder = incomingOrder.OrderUpdateId == 0 &&
            (string.IsNullOrEmpty(activeOrderId) ||
             !string.Equals(activeOrderId, incomingOrder.OrderId, StringComparison.OrdinalIgnoreCase));
        if (isNewBaseOrder) SafeCancelActionToken();
    }

    private void SafeCancelActionToken()
    {
        try { _actionCts?.Cancel(); }
        catch (ObjectDisposedException) { }
    }

    private static bool PayloadUsesLegacyInstantActionsProperty(string payload)
    {
        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.ValueKind == JsonValueKind.Object &&
                   document.RootElement.TryGetProperty("instantActions", out _);
        }
        catch (JsonException)
        {
            return false;
        }
    }

    /// <summary>
    /// Ghi kết quả kiểm tra VDA5050 ra log để đọc trực tiếp trong logs/simulator-*.log:
    /// PASS khi sạch, FAIL kèm ruleId/severity/expected/actual khi có vi phạm.
    /// </summary>
    private void LogConformanceFindings(IReadOnlyList<ConformanceFinding> findings, string topicType)
    {
        if (findings.Count == 0)
        {
            _logger.LogInformation(
                "[VDA5050][PASS] {Serial} {TopicType}: không có vi phạm",
                _config.SerialNumber, topicType);
            return;
        }

        foreach (var f in findings)
        {
            _logger.LogWarning(
                "[VDA5050][{Severity}] {RuleId} {Serial} {TopicType} order={OrderId}#{UpdateId}: {Message} | expected={Expected} | actual={Actual}",
                f.Severity, f.RuleId, _config.SerialNumber, topicType,
                f.OrderId ?? "-", f.OrderUpdateId?.ToString() ?? "-",
                f.Message, f.Expected ?? "-", f.Actual ?? "-");
        }
    }

    private static string FormatConformanceSummary(IReadOnlyList<ConformanceFinding> findings)
    {
        if (findings.Count == 0) return "VDA5050 2.0 OK";
        var errors = findings.Count(f => string.Equals(f.Severity, "ERROR", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(f.Severity, "FATAL", StringComparison.OrdinalIgnoreCase) ||
                                         string.Equals(f.Severity, "CRITICAL", StringComparison.OrdinalIgnoreCase));
        var warnings = findings.Count - errors;
        return $"VDA5050: {errors} lỗi, {warnings} cảnh báo";
    }
}
