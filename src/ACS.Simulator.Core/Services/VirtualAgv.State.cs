using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;
using MQTTnet;
using MQTTnet.Protocol;
using System.Text.Json;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Đồng bộ trạng thái xe và gửi bản tin VDA qua MQTT.</summary>
public partial class VirtualAgv
{
    private void SyncOrderStates()
    {
        if (_currentOrder == null) return;
        _currentState.NodeStates.Clear();
        _currentState.NodeStates.AddRange(StateSnapshotBuilder.BuildNodeStates(
            _currentOrder,
            _currentNodeIndex,
            _currentState.LastNodeId,
            _currentState.LastNodeSequenceId));
        _currentState.EdgeStates.Clear();
        if (_isMoving && GetCurrentEdge() is { } orderEdge)
        {
            _currentState.EdgeStates.Add(new EdgeState
            {
                EdId = orderEdge.EdgeId,
                SequenceId = orderEdge.SequenceId,
                Released = _currentOrder.Nodes[_currentNodeIndex].Released
            });
        }
        if (_currentOrder.Edges.Count > 0 && _currentNodeIndex < _currentOrder.Nodes.Count)
        {
            var edgeStartIndex = Math.Clamp(_currentNodeIndex, 0, Math.Max(0, _currentOrder.Nodes.Count - 1));
            var minimumSequenceId = _currentOrder.Nodes.Count > 0
                ? _currentOrder.Nodes[edgeStartIndex].SequenceId
                : 0;
            foreach (var edge in _currentOrder.Edges
                .Where(edge => edge.SequenceId >= minimumSequenceId)
                .OrderBy(edge => edge.SequenceId))
            {
                AddEdgeStateIfMissing(edge);
            }
        }
    }

    private void AddEdgeStateIfMissing(Edge edge)
    {
        if (_currentState.EdgeStates.Any(existing =>
                existing.SequenceId == edge.SequenceId &&
                string.Equals(existing.EdId, edge.EdgeId, StringComparison.OrdinalIgnoreCase)))
        {
            return;
        }

        _currentState.EdgeStates.Add(new EdgeState
        {
            EdId = edge.EdgeId,
            SequenceId = edge.SequenceId,
            Released = edge.Released,
            Trajectory = edge.Trajectory
        });
    }

    private string BuildStatePublishKey() => StateSnapshotBuilder.BuildPublishKey(_currentState);

    private void ReportConformanceTimeouts()
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var findings = _conformanceTracker.CheckPendingTimeouts(now);
        foreach (var finding in findings)
        {
            _logger.LogWarning(
                "[VDA5050][{Severity}] {RuleId} {Serial}: {Message} | expected={Expected} | actual={Actual}",
                finding.Severity, finding.RuleId, _config.SerialNumber,
                finding.Message, finding.Expected ?? "-", finding.Actual ?? "-");
            try { ConformanceFindingRecorded?.Invoke(finding, null); }
            catch { /* observer lỗi không được chặn publish state */ }
        }
    }

    /// <summary>Self-check state trước khi publish; chỉ báo finding khi có lỗi, dedupe 5 phút/rule.</summary>
    private void ReportStateConformance(Vda5050State state)
    {
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        var findings = Vda5050StateConformanceChecks.ValidateState(state, now);
        if (findings.Count == 0) return;

        foreach (var finding in findings)
        {
            if (_stateCheckReported.TryGetValue(finding.RuleId, out var previous) &&
                previous.Message == finding.Message &&
                now - previous.At < TimeSpan.FromMinutes(5))
                continue;

            _stateCheckReported[finding.RuleId] = (finding.Message, now);
            _logger.LogWarning(
                "[VDA5050][STATE][{Severity}] {RuleId} {Serial}: {Message} | expected={Expected} | actual={Actual}",
                finding.Severity, finding.RuleId, _config.SerialNumber,
                finding.Message, finding.Expected ?? "-", finding.Actual ?? "-");
            try { ConformanceFindingRecorded?.Invoke(finding, null); }
            catch { /* observer lỗi không được chặn publish state */ }
        }
    }

    private async Task PublishStateAsync(bool immediate)
    {
        SyncOrderStates();
        ReportConformanceTimeouts();
        if (!_mqttClient.IsConnected) return;

        var now = _timeProvider.GetUtcNow().UtcDateTime;
        if (!immediate && _batteryConfig.Enabled)
        {
            double elapsedMinutes = (now - _lastIdleDrainTime).TotalMinutes;
            _lastIdleDrainTime = now;

            if (_isCharging)
            {
                _batteryLevel = Math.Min(100.0, _batteryLevel + _batteryConfig.ChargeRatePerMinute * elapsedMinutes);
                _currentState.BatteryState.BatteryCharge = _batteryLevel;
                _currentState.BatteryState.Reach = CalculateReach(_batteryLevel);
                if (_batteryLevel >= 100.0)
                {
                    _isCharging = false;
                    _currentState.BatteryState.Charging = false;
                    _logger.LogInformation("{Serial} stopped charging at full battery", _config.SerialNumber);
                }
            }
            else if (!_isMoving && _batteryConfig.IdleTrickleChargeEnabled)
            {
                _batteryLevel = Math.Min(
                    100.0,
                    _batteryLevel + _batteryConfig.IdleTrickleChargeRatePerMinute * elapsedMinutes);
                _currentState.BatteryState.BatteryCharge = _batteryLevel;
                _currentState.BatteryState.Reach = CalculateReach(_batteryLevel);
            }

            await CheckBatteryWarningAsync();
        }

        if (string.IsNullOrWhiteSpace(_currentState.LastNodeId)) TryPopulateLastNodeIdFromCurrentPose();

        await _statePublisher.PublishStateAsync(_currentState, immediate);
    }

    // Xóa vận tốc trên cả hai bản tin để ACS không dự báo xe đang chạy sau khi dừng.
    private void ZeroStoppedVelocities()
    {
        _currentState.Velocity ??= new Velocity();
        _currentState.Velocity.Vx = 0;
        _currentState.Velocity.Vy = 0;
        _currentState.Velocity.Omega = 0;

        _currentVisualization.Velocity ??= new Velocity();
        _currentVisualization.Velocity.Vx = 0;
        _currentVisualization.Velocity.Vy = 0;
        _currentVisualization.Velocity.Omega = 0;
    }

    /// <summary>
    /// Test seam: seed non-zero velocities then apply startPause without MQTT publish.
    /// Returns the JSON payload PublishStateAsync(true) would emit after the pause.
    /// </summary>
    internal async Task<(string StateJson, Velocity StateVelocity, Velocity VizVelocity)> ProcessStartPauseForTestsAsync(
        double seedVx = 1.5,
        double seedVy = -1.5,
        double seedOmega = 0.2)
    {
        SeedVelocityForTests(seedVx, seedVy, seedOmega);
        await ProcessInstantActionsAsync(new Vda5050InstantActions
        {
            Manufacturer = _config.Manufacturer,
            SerialNumber = _config.SerialNumber,
            Actions =
            [
                new VdaAction
                {
                    ActionType = InstantActionType.StartPause,
                    ActionId = "test-start-pause"
                }
            ]
        });
        // ProcessInstantActionsAsync already calls PublishStateAsync (may fail without broker).
        // Capture the same payload shape PublishStateAsync would serialize.
        SyncOrderStates();
        _currentState.HeaderId = GetNextHeaderId();
        _currentState.Timestamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("o");
        var json = JsonSerializer.Serialize(_currentState);
        return (
            json,
            CloneVelocity(_currentState.Velocity),
            CloneVelocity(_currentVisualization.Velocity));
    }

    /// <summary>
    /// Test seam: seed non-zero velocities then apply emergency-stop side effect without MQTT.
    /// </summary>
    internal async Task<(string StateJson, Velocity StateVelocity, Velocity VizVelocity)> ProcessEmergencyStopForTestsAsync(
        double seedVx = 1.5,
        double seedVy = -1.5,
        double seedOmega = 0.2)
    {
        SeedVelocityForTests(seedVx, seedVy, seedOmega);
        await InjectErrorTemplateInternalAsync(new ErrorTemplate
        {
            Name = "EMERGENCY_STOP",
            ErrorType = "safety",
            ErrorLevel = "FATAL",
            Description = "Emergency stop triggered - eStop = MANUAL",
            SideEffect = ErrorSideEffect.EmergencyStop
        });
        SyncOrderStates();
        _currentState.HeaderId = GetNextHeaderId();
        _currentState.Timestamp = _timeProvider.GetUtcNow().UtcDateTime.ToString("o");
        var json = JsonSerializer.Serialize(_currentState);
        return (
            json,
            CloneVelocity(_currentState.Velocity),
            CloneVelocity(_currentVisualization.Velocity));
    }

    private void SeedVelocityForTests(double vx, double vy, double omega)
    {
        _currentState.Driving = true;
        _currentState.Paused = false;
        _currentState.Velocity ??= new Velocity();
        _currentState.Velocity.Vx = vx;
        _currentState.Velocity.Vy = vy;
        _currentState.Velocity.Omega = omega;
        _currentVisualization.Velocity ??= new Velocity();
        _currentVisualization.Velocity.Vx = vx;
        _currentVisualization.Velocity.Vy = vy;
        _currentVisualization.Velocity.Omega = omega;
    }

    /// <summary>Test seam: process a full order without MQTT/event-loop.</summary>
    internal async Task ProcessOrderForTestsAsync(Vda5050Order order)
    {
        await ProcessOrderAsync(order);
        RefreshSnapshot();
    }

    /// <summary>Test seam: snapshot the assembled order after applying one or more updates.</summary>
    internal Vda5050Order? GetCurrentOrderForTests()
        => _currentOrder == null ? null : CloneIncomingOrder(_currentOrder);

    /// <summary>Test seam: the live state object, for asserting charging and error reporting.</summary>
    internal Vda5050State GetCurrentStateForTests() => _currentState;

    /// <summary>Test seam: visualization map id after applying simulator map translations.</summary>
    internal string GetCurrentVisualizationMapIdForTests() => _currentVisualization.AgvPosition?.MapId ?? string.Empty;

    /// <summary>Test seam: battery level, and a way to place the AGV at a chosen level.</summary>
    internal double BatteryLevelForTests
    {
        get => _batteryLevel;
        set
        {
            _batteryLevel = value;
            _currentState.BatteryState.BatteryCharge = value;
        }
    }

    /// <summary>Test seam: run one periodic battery/state tick with a controlled elapsed time.</summary>
    internal Task RunBatteryTickForTestsAsync(TimeSpan elapsed)
    {
        _lastIdleDrainTime = _timeProvider.GetUtcNow().UtcDateTime - elapsed;
        return PublishStateAsync(immediate: false);
    }

    /// <summary>Test seam: process a single instant action without MQTT.</summary>
    internal async Task ProcessInstantActionForTestsAsync(string actionType, string actionId)
    {
        await ProcessInstantActionsAsync(new Vda5050InstantActions
        {
            Manufacturer = _config.Manufacturer,
            SerialNumber = _config.SerialNumber,
            Actions =
            [
                new VdaAction
                {
                    ActionType = actionType,
                    ActionId = actionId
                }
            ]
        });
        RefreshSnapshot();
    }

    /// <summary>Test seam: process a deserialized instant-action message without MQTT.</summary>
    internal async Task ProcessInstantActionsForTestsAsync(Vda5050InstantActions instantActions)
    {
        await ProcessInstantActionsAsync(instantActions);
        RefreshSnapshot();
    }

    /// <summary>Test seam: start actor loop so MQTT-style command enqueue is serialized.</summary>
    internal Task StartActorForTestsAsync() => StartAsync();

    /// <summary>Test seam: stop actor loop after ingress tests.</summary>
    internal Task StopActorForTestsAsync() => StopAsync();

    /// <summary>Test seam: enqueue order through the actor channel (not direct ProcessOrderAsync).</summary>
    internal Task EnqueueOrderForTestsAsync(Vda5050Order order)
        => _commandChannel.Writer.WriteAsync(new ProcessOrderCmd(order)).AsTask();

    /// <summary>Test seam: mirror MQTT order ingress, including replacement cancellation.</summary>
    internal async Task EnqueueMqttOrderForTestsAsync(Vda5050Order order)
    {
        var echoDelaySec = OrderEchoDelaySeconds;
        if (echoDelaySec > 0)
        {
            await Task.Delay(TimeSpan.FromSeconds(echoDelaySec));
        }
        CancelActionForIncomingOrderIfReplacing(order);
        await _commandChannel.Writer.WriteAsync(new ProcessOrderCmd(order));
    }

    /// <summary>
    /// Test seam: mirror MQTT instantActions ingress — cancelOrder cancels action CTS;
    /// startPause only sets the atomic latch; actor owns ProcessInstantActions mutations.
    /// </summary>
    internal async Task EnqueueMqttInstantActionsForTestsAsync(string actionType, string actionId)
    {
        var isCancel = actionType.Equals(InstantActionType.CancelOrder, StringComparison.OrdinalIgnoreCase) ||
                       actionType.Equals("cancelOrder", StringComparison.OrdinalIgnoreCase);
        var isStartPause = actionType.Equals(InstantActionType.StartPause, StringComparison.OrdinalIgnoreCase) ||
                           actionType.Equals("startPause", StringComparison.OrdinalIgnoreCase) ||
                           actionType.Equals("pause", StringComparison.OrdinalIgnoreCase);
        var isStopPause = actionType.Equals(InstantActionType.StopPause, StringComparison.OrdinalIgnoreCase) ||
                          actionType.Equals("stopPause", StringComparison.OrdinalIgnoreCase) ||
                          actionType.Equals("resume", StringComparison.OrdinalIgnoreCase);

        if (isCancel)
        {
            _actionCts?.Cancel();
        }

        if (isStartPause)
        {
            _pauseLatched = true;
        }
        else if (isStopPause)
        {
            _pauseLatched = false;
        }

        await _commandChannel.Writer.WriteAsync(new ProcessInstantActionsCmd(new Vda5050InstantActions
        {
            Manufacturer = _config.Manufacturer,
            SerialNumber = _config.SerialNumber,
            Actions =
            [
                new VdaAction
                {
                    ActionType = actionType,
                    ActionId = actionId
                }
            ]
        }));
    }

    internal void CancelActionTokenForTests()
        => _actionCts?.Cancel();

    internal async Task AdvanceActionsForTestsAsync(TimeSpan elapsed)
    {
        await AdvanceActionsAsync(_timeProvider.GetUtcNow().UtcDateTime.Add(elapsed));
        RefreshSnapshot();
    }

    internal int PendingActionCountForTests => _actionScheduler.Count;

    internal async Task RunMovementTickForTestsAsync()
    {
        await UpdateMovementAsync();
        RefreshSnapshot();
    }

    internal string? GetActionStatusForTests(string actionId)
        => _currentState.ActionStates
            .FirstOrDefault(a => string.Equals(a.ActionId, actionId, StringComparison.OrdinalIgnoreCase))
            ?.ActionStatus;

    internal bool GetPausedForTests() => _currentState.Paused == true;

    internal bool GetDrivingForTests() => _currentState.Driving;

    internal bool GetPauseLatchedForTests() => _pauseLatched;

    internal IReadOnlyList<Load> GetLoadsForTests()
        => _currentState.Loads.ToList();

    private static Velocity CloneVelocity(Velocity? source)
        => new()
        {
            Vx = source?.Vx ?? 0,
            Vy = source?.Vy ?? 0,
            Omega = source?.Omega ?? 0
        };

    private Task PublishVisualizationAsync() => _statePublisher.PublishVisualizationAsync(_currentVisualization);

    private async Task CheckBatteryWarningAsync()
    {
        if (!_batteryConfig.Enabled) return;

        bool shouldWarn = _batteryLevel < _batteryConfig.CriticalLevel;

        if (shouldWarn && !_batteryWarningActive)
        {
            _batteryWarningActive = true;
            var existing = _currentState.Errors.FirstOrDefault(e => e.ErrorType == "BATTERY_CRITICAL");
            if (existing == null)
            {
                _currentState.Errors.Add(new VdaError
                {
                    ErrorType = "BATTERY_CRITICAL",
                    ErrorLevel = "WARNING",
                    ErrorDescription = $"Battery level critical: {_batteryLevel:F1}%"
                });
                _logger.LogWarning("{Serial} has low battery at {Level:F1}%", _config.SerialNumber, _batteryLevel);
            }
        }
        else if (!shouldWarn && _batteryWarningActive)
        {
            _batteryWarningActive = false;
            _currentState.Errors.RemoveAll(e => e.ErrorType == "BATTERY_CRITICAL");
        }

        await Task.CompletedTask;
    }
}
