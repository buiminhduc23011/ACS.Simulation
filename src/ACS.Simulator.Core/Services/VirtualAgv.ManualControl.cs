using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Điều khiển xe thủ công và xác định node theo bản đồ đang dùng.</summary>
public partial class VirtualAgv
{
    public void SetMapGraph(SimMapGraph? graph)
    {
        _mapGraph = graph;
        if (graph != null && !string.IsNullOrEmpty(graph.MapId)) AddMapGraph(graph);
        else TryPopulateLastNodeIdFromCurrentPose();
    }

    public void AddMapGraph(SimMapGraph graph)
    {
        if (graph == null || string.IsNullOrEmpty(graph.MapId)) return;
        _mapGraphs[graph.MapId] = graph;
        _mapGraph ??= graph;
        TryPopulateLastNodeIdFromCurrentPose();
    }

    private void TryPopulateLastNodeIdFromCurrentPose()
    {
        if (!string.IsNullOrWhiteSpace(_currentState.LastNodeId)) return;
        _currentState.LastNodeId = ResolveNearestNodeIdOnCurrentMap() ?? string.Empty;
    }

    private string? ResolveNearestNodeIdOnCurrentMap()
    {
        var graph = ResolveCurrentMapGraph();
        if (graph == null || graph.Nodes.Count == 0) return null;

        string? nearestNodeId = null;
        var bestDistanceSquared = double.MaxValue;
        foreach (var node in graph.Nodes.Values)
        {
            var dx = node.X - _currentX;
            var dy = node.Y - _currentY;
            var distanceSquared = (dx * dx) + (dy * dy);
            if (distanceSquared < bestDistanceSquared)
            {
                bestDistanceSquared = distanceSquared;
                nearestNodeId = node.NodeId;
            }
        }

        return ToReportedNodeId(nearestNodeId, graph);
    }

    /// <summary>Đổi nodeId map sang giá trị xe báo ra ngoài; xe line từ báo RFID tag, thiếu tag → mất vị trí + lỗi.</summary>
    private string? ToReportedNodeId(string? nodeId, SimMapGraph? graph = null)
    {
        if (!_config.IsLineGuided || string.IsNullOrWhiteSpace(nodeId)) return nodeId;
        graph ??= ResolveCurrentMapGraph();
        var tag = graph is not null && graph.Nodes.TryGetValue(nodeId, out var node)
            ? node.RfidTag
            : null;
        if (!string.IsNullOrWhiteSpace(tag)) return tag;
        RaiseMissingTagError(nodeId);
        return null;
    }

    private void RaiseMissingTagError(string nodeId)
    {
        var errors = _currentState?.Errors;
        if (errors == null || errors.Any(e => e.ErrorType == MissingTagErrorType)) return;
        _logger.LogWarning("{Serial} cannot report node {NodeId} on map {MapId} because its RFID tag is missing",
            _config.SerialNumber, nodeId, _currentMapId);
        errors.Add(new VdaError
        {
            ErrorType = MissingTagErrorType,
            ErrorLevel = "FATAL",
            ErrorDescription = $"Node {nodeId} has no RFID tag on map {_currentMapId}"
        });
    }

    private const string MissingTagErrorType = "missingRfidTag";

    private SimMapGraph? ResolveCurrentMapGraph()
    {
        if (!string.IsNullOrWhiteSpace(_currentMapId) && _mapGraphs.TryGetValue(_currentMapId, out var currentGraph)) return currentGraph;

        if (_mapGraph != null &&
            (string.IsNullOrWhiteSpace(_mapGraph.MapId) ||
             string.IsNullOrWhiteSpace(_currentMapId) ||
             string.Equals(_mapGraph.MapId, _currentMapId, StringComparison.OrdinalIgnoreCase)))
        {
            return _mapGraph;
        }

        return null;
    }

    /// <summary>Xác định xe cản đường để giữ khoảng cách khi di chuyển.</summary>
    public void SetMovementBlockResolver(
        Func<string, double, double, double, double, double, bool, string, string?> resolver)
    {
        _movementBlockResolver = resolver;
    }

    public void SetSpeed(double speed)
    {
        if (!_isRunning) { _movementConfig.MaxSpeed = speed; RefreshSnapshot(); return; }
        _commandChannel.Writer.TryWrite(new SetSpeedCmd(speed));
    }

    /// <inheritdoc/>
    public void SetMotionConfig(double maxSpeed, double acceleration, double deceleration)
    {
        if (!_isRunning)
        {
            _movementConfig.MaxSpeed = maxSpeed;
            _movementConfig.Acceleration = acceleration;
            _movementConfig.Deceleration = deceleration;
            RefreshSnapshot();
            return;
        }
        _commandChannel.Writer.TryWrite(new SetMotionConfigCmd(maxSpeed, acceleration, deceleration));
    }

    /// <inheritdoc/>
    public (double MaxSpeed, double Acceleration, double Deceleration) GetMotionConfig()
        => _snapshot is { } s
            ? (s.MaxSpeed, s.Acceleration, s.Deceleration)
            : (_movementConfig.MaxSpeed, _movementConfig.Acceleration, _movementConfig.Deceleration);

    /// <inheritdoc/>
    public void SetActionsConfig(int liftDurationMs, int lowerDurationMs, int genericActionDurationMs, int loadStateDelayMs)
    {
        if (!_isRunning)
        {
            _actionsConfig.LiftDurationMs = liftDurationMs;
            _actionsConfig.LowerDurationMs = lowerDurationMs;
            _actionsConfig.GenericActionDurationMs = genericActionDurationMs;
            _actionsConfig.LoadStateDelayMs = loadStateDelayMs;
            RefreshSnapshot();
            return;
        }
        _commandChannel.Writer.TryWrite(new SetActionsConfigCmd(liftDurationMs, lowerDurationMs, genericActionDurationMs, loadStateDelayMs));
    }

    /// <inheritdoc/>
    public (int LiftDurationMs, int LowerDurationMs, int GenericActionDurationMs, int LoadStateDelayMs) GetActionsConfig()
        => _snapshot is { } s
            ? (s.LiftDurationMs, s.LowerDurationMs, s.GenericActionDurationMs, s.LoadStateDelayMs)
            : (_actionsConfig.LiftDurationMs, _actionsConfig.LowerDurationMs, _actionsConfig.GenericActionDurationMs, _actionsConfig.LoadStateDelayMs);

    /// <summary>AGV stop thì event loop không chạy — ghi pin trực tiếp để cập nhật ngay.</summary>
    public void SetBatteryLevel(double level)
    {
        if (!_isRunning) { ApplyBatteryLevel(level); RefreshSnapshot(); return; }
        _commandChannel.Writer.TryWrite(new SetBatteryCmd(level));
    }

    /// <inheritdoc/>
    public void SetBatteryChargeConfig(double fullChargeHours)
    {
        if (!double.IsFinite(fullChargeHours) || fullChargeHours <= 0) return;
        if (!_isRunning) { ApplyBatteryChargeHours(fullChargeHours); return; }
        _commandChannel.Writer.TryWrite(new SetBatteryChargeCmd(fullChargeHours));
    }

    /// <inheritdoc/>
    public double GetFullChargeHours() => _snapshot?.FullChargeHours ?? _batteryConfig.FullChargeHours;

    private void ApplyBatteryChargeHours(double fullChargeHours)
    {
        _batteryConfig.FullChargeHours = fullChargeHours;
        RefreshSnapshot();
    }

    /// <inheritdoc/>
    public void SetBatteryDrainConfig(double continuousOperatingHours)
    {
        if (!double.IsFinite(continuousOperatingHours) || continuousOperatingHours <= 0) return;
        if (!_isRunning) { ApplyBatteryDrainHours(continuousOperatingHours); return; }
        _commandChannel.Writer.TryWrite(new SetBatteryDrainCmd(continuousOperatingHours));
    }

    /// <inheritdoc/>
    public double GetContinuousOperatingHours() => _snapshot?.ContinuousOperatingHours ?? _batteryConfig.ContinuousOperatingHours;

    private void ApplyBatteryDrainHours(double continuousOperatingHours)
    {
        _batteryConfig.ContinuousOperatingHours = continuousOperatingHours;
        RefreshSnapshot();
    }

    private void ApplyBatteryLevel(double level)
    {
        _batteryLevel = Math.Clamp(level, 0, 100);
        _currentState.BatteryState.BatteryCharge = _batteryLevel;
        _currentState.BatteryState.Reach = CalculateReach(_batteryLevel);
    }
    /// <summary>Đổi operatingMode qua event loop; false = loop không xử lý kịp (timeout/channel đóng).</summary>
    public async Task<bool> SetOperatingModeAsync(string mode)
    {
        var normalized = NormalizeOperatingMode(mode);

        var currentMode = _isRunning ? _snapshot?.OperatingMode ?? _currentState.OperatingMode : _currentState.OperatingMode;
        if (string.Equals(currentMode, normalized, StringComparison.OrdinalIgnoreCase)) return true;

        // AGV stop: loop không chạy — ghi trực tiếp để preset mode cho lần start sau.
        if (!_isRunning)
        {
            _currentState.OperatingMode = normalized;
            RefreshSnapshot();
            return true;
        }

        // Takeover khỏi AUTOMATIC: hủy action đang chạy để event loop thoát block
        // và xử lý lệnh mode ngay, thay vì xếp hàng sau held action.
        if (!string.Equals(normalized, "AUTOMATIC", StringComparison.OrdinalIgnoreCase)) _actionCts?.Cancel();

        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commandChannel.Writer.TryWrite(new SetOperatingModeCmd(mode, completion))) return false;

        // Loop có thể kẹt trong action dài (PICK/DROP, held action…) — chờ đủ lâu
        // để lệnh được xử lý thay vì báo fail giả trong khi xe đang bận.
        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(20)); }
        catch (TimeoutException) { return false; }
    }
    public void ClearOrderState()
    {
        if (!_isRunning)
        {
            _currentState.OrderId = "";
            _currentState.OrderUpdateId = 0;
            RefreshSnapshot();
            return;
        }
        _commandChannel.Writer.TryWrite(new ClearOrderStateCmd());
    }
    public async Task LiftAsync()
    {
        if (!_isRunning) await LiftInternalAsync();
        else _commandChannel.Writer.TryWrite(new LiftCmd());
    }

    public async Task LowerAsync()
    {
        if (!_isRunning) await LowerInternalAsync();
        else _commandChannel.Writer.TryWrite(new LowerCmd());
    }

    /// <summary>
    /// Test hook: giữ action ở WAITING cho tới khi tắt. Ghi trực tiếp volatile flag
    /// để tắt được cả khi event loop đang bị hold.
    /// </summary>
    public void SetHoldActions(bool enabled)
    {
        if (_holdActions == enabled) return;
        _holdActions = enabled;
        var current = _snapshot;
        if (current != null) _snapshot = current with { IsHoldingActions = enabled };
        _logger.LogInformation(
            "AGV {SerialNumber} action hold {State}",
            _config.SerialNumber,
            enabled ? "ON" : "OFF");
    }

    /// <inheritdoc/>
    public void SetOrderEchoDelay(double delaySeconds)
    {
        var clamped = double.IsFinite(delaySeconds) ? Math.Clamp(delaySeconds, 0, MaxOrderEchoDelaySeconds) : 0;
        Interlocked.Exchange(ref _orderEchoDelayBits, BitConverter.DoubleToInt64Bits(clamped));
        var current = _snapshot;
        if (current != null) _snapshot = current with { OrderEchoDelaySeconds = clamped };
    }

    /// <inheritdoc/>
    public IReadOnlyList<InboundMqttMessage> GetRecentInboundMessages()
    {
        lock (_inboundMessagesLock)
        {
            return _inboundMessages.ToList();
        }
    }

    /// <inheritdoc/>
    public IReadOnlyList<ConformanceFinding> GetRecentConformanceFindings()
    {
        lock (_inboundMessagesLock)
        {
            return _conformanceFindings.ToList();
        }
    }

    /// <summary>Giữ bản tin MQTT gốc để xem trên màn hình điều khiển.</summary>
    private void RecordInboundMqttMessage(
        string topicType,
        string topic,
        string payload,
        bool accepted,
        string? note = null,
        IReadOnlyList<ConformanceFinding>? findings = null)
    {
        var entry = new InboundMqttMessage
        {
            Timestamp = _timeProvider.GetUtcNow().UtcDateTime,
            TopicType = topicType,
            Topic = topic,
            Payload = payload,
            Accepted = accepted,
            Note = note,
            Findings = findings?.ToList() ?? new List<ConformanceFinding>()
        };

        InboundMqttMessage? previousSameTopic = null;
        if (entry.Findings.Count > 0)
            _lastInboundByTopicType.TryGetValue(topicType, out previousSameTopic);

        lock (_inboundMessagesLock)
        {
            _inboundMessages.AddFirst(entry);
            while (_inboundMessages.Count > MaxInboundMqttMessages)
            {
                _inboundMessages.RemoveLast();
            }

            foreach (var finding in entry.Findings)
            {
                _conformanceFindings.AddFirst(finding);
                while (_conformanceFindings.Count > MaxConformanceFindings)
                {
                    _conformanceFindings.RemoveLast();
                }
            }
        }

        _lastInboundByTopicType[topicType] = entry;

        if (entry.Findings.Count == 0) return;

        var snapshot = _snapshot;
        var incident = new ConformanceIncidentContext(
            IncidentId: Guid.NewGuid().ToString("N")[..12],
            CapturedAtUtc: entry.Timestamp,
            Current: new ConformanceIncidentPayload(
                entry.Timestamp.ToString("o"), entry.TopicType, entry.Topic, entry.Payload, entry.Accepted, entry.Note),
            PreviousSameTopic: previousSameTopic is null ? null : new ConformanceIncidentPayload(
                previousSameTopic.Timestamp.ToString("o"), previousSameTopic.TopicType, previousSameTopic.Topic,
                previousSameTopic.Payload, previousSameTopic.Accepted, previousSameTopic.Note),
            OperatingMode: snapshot?.OperatingMode,
            OrderId: snapshot?.OrderId,
            OrderUpdateId: snapshot?.OrderUpdateId,
            LastNodeId: snapshot?.LastNodeId,
            LastNodeSequenceId: snapshot?.LastNodeSequenceId);

        foreach (var finding in entry.Findings)
        {
            try { ConformanceFindingRecorded?.Invoke(finding, incident); }
            catch { /* observer lỗi không được làm hỏng MQTT ingress */ }
        }
    }
    public async Task<int> ClearLoadsAsync()
    {
        if (!_isRunning)
        {
            var count = _currentState.Loads.Count;
            _currentState.Loads.Clear();
            _hasLoad = false;
            _actionScheduler.Clear();
            _pendingHardNodeActions.Clear();
            RefreshSnapshot();
            return count;
        }

        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (!_commandChannel.Writer.TryWrite(new ClearLoadsCmd(completion)))
        {
            return -1;
        }

        try { return await completion.Task.WaitAsync(TimeSpan.FromSeconds(5)); }
        catch (TimeoutException) { return -1; }
    }

    public void SetPosition(double x, double y, double theta, string mapId)
    {
        var resolvedMapId = ResolveInboundMapId(mapId);
        // Loop không chạy thì áp dụng trực tiếp để teleport AGV đang stop vẫn có hiệu lực.
        if (!_isRunning)
        {
            SetPositionInternal(x, y, theta, resolvedMapId);
            RefreshSnapshot();
            return;
        }
        // Cập nhật trước khi xếp lệnh để timer không dừng xe giữa lúc kéo.
        _lastManualPositionUpdate = _timeProvider.GetUtcNow().UtcDateTime;
        _commandChannel.Writer.TryWrite(new SetPositionCmd(x, y, theta, resolvedMapId));
    }

    private void SetPositionInternal(double x, double y, double theta, string mapId)
    {
        var previousX = _currentX;
        var previousY = _currentY;
        var previousTheta = _currentTheta;
        var now = _timeProvider.GetUtcNow().UtcDateTime;
        _currentSpeed = 0.0;

        ApplyPositionInternal(x, y, theta, mapId);
        _currentState.LastNodeId = ResolveNearestNodeIdOnCurrentMap() ?? string.Empty;
        UpdateManualVelocity(previousX, previousY, previousTheta, now);
        _lastManualPositionUpdate = now;
        if (_isRunning) StartManualPositionPublishing();
    }

    private void ApplyInitializedPositionInternal(
        double x,
        double y,
        double theta,
        string mapId,
        string? lastNodeId)
    {
        ClearNavigation();
        ApplyPositionInternal(x, y, theta, mapId);
        _targetX = x;
        _targetY = y;
        _currentState.LastNodeId = string.IsNullOrWhiteSpace(lastNodeId)
            ? ResolveNearestNodeIdOnCurrentMap() ?? string.Empty
            : lastNodeId.Trim();
        _currentState.LastNodeSequenceId = 0;
        _currentState.DistanceSinceLastNode = 0;
        RestorePosition();
        _lastManualPoseAt = DateTime.MinValue;
        _lastManualPositionUpdate = DateTime.MinValue;
        _logger.LogInformation("{Serial} initialized position on map {MapId} at node {NodeId}",
            _config.SerialNumber, mapId, _currentState.LastNodeId);
    }

    private void ApplyPositionInternal(double x, double y, double theta, string mapId)
    {
        _currentX = x;
        _currentY = y;
        _currentTheta = theta;
        _targetTheta = theta;
        _arrivalTheta = null;
        _isReversing = false;
        _currentMapId = mapId;

        _currentState.AgvPosition!.X = x;
        _currentState.AgvPosition.Y = y;
        _currentState.AgvPosition.Theta = ToServerTheta(theta);
        _currentState.AgvPosition.MapId = mapId;
        _currentVisualization.AgvPosition!.X = x;
        _currentVisualization.AgvPosition.Y = y;
        _currentVisualization.AgvPosition.Theta = ToServerTheta(theta);
        _currentVisualization.AgvPosition.MapId = mapId;
    }

    private string ResolveInboundMapId(string? mapId)
    {
        if (string.IsNullOrWhiteSpace(mapId)) return mapId ?? string.Empty;

        var trimmed = mapId.Trim();
        return _mapIdMappings.TryGetValue(trimmed, out var mapped) && !string.IsNullOrWhiteSpace(mapped)
            ? mapped
            : trimmed;
    }

    // Khi ngừng kéo, timer chỉ xếp lệnh dừng để vòng lặp của xe tự xử lý.
    private void StartManualPositionPublishing()
    {
        if (_manualPositionTimer != null) return;
        StartVisualizationTimer();
        _manualPositionTimer = new Timer(_ =>
        {
            var idle = _timeProvider.GetUtcNow().UtcDateTime - _lastManualPositionUpdate;
            if (idle > ManualPositionTimeout) _commandChannel.Writer.TryWrite(ManualPositionStopCmd.Instance);
        }, null, ManualPositionTimeout, TimeSpan.FromMilliseconds(200));
    }

    private void UpdateManualVelocity(double previousX, double previousY, double previousTheta, DateTime now)
    {
        double velocityX = 0;
        double velocityY = 0;
        double omega = 0;

        if (_lastManualPoseAt != DateTime.MinValue)
        {
            var dt = (now - _lastManualPoseAt).TotalSeconds;
            if (dt > 1e-6)
            {
                velocityX = (_currentX - previousX) / dt;
                velocityY = (_currentY - previousY) / dt;
                omega = NormalizeAngle(_currentTheta - previousTheta) / dt;
            }
        }

        _lastManualPoseAt = now;
        _currentState.Velocity!.Vx = velocityX;
        _currentState.Velocity.Vy = velocityY;
        _currentState.Velocity.Omega = omega;
        _currentVisualization.Velocity!.Vx = velocityX;
        _currentVisualization.Velocity.Vy = velocityY;
        _currentVisualization.Velocity.Omega = omega;

        if (!_isMoving)
        {
            _currentState.Driving =
                Math.Abs(velocityX) > ManualVelocityEpsilon ||
                Math.Abs(velocityY) > ManualVelocityEpsilon ||
                Math.Abs(omega) > ManualVelocityEpsilon;
        }
    }
}
