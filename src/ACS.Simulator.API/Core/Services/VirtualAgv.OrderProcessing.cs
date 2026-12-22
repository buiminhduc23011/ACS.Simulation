using System.Globalization;
using System.Linq;
using System.Text.Json;
using ACS.Simulator.API.Core.Models;
using Microsoft.Extensions.Logging;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Nhận order, chạy từng node và xử lý instant action trong vòng lặp của xe.</summary>
public partial class VirtualAgv
{
    private async Task ProcessOrderAsync(Vda5050Order order)
    {
        if (PendingCancel is not null) return;
        var effectiveOrder = TranslateIncomingOrderMapIds(order);
        bool isOrderUpdate = _currentOrder != null && _currentOrder.OrderId == effectiveOrder.OrderId;
        if (isOrderUpdate && effectiveOrder.OrderUpdateId <= _currentOrder!.OrderUpdateId) return;
        if (_currentOrder != null && !isOrderUpdate && effectiveOrder.OrderUpdateId > 0) return;

        if (isOrderUpdate)
        {
            // Nối tuyến không thay token của action đang chạy.
            await ApplyCompatibilityOrderUpdateAsync(effectiveOrder);
            return;
        }

        if (effectiveOrder.Nodes.Count == 0)
        {
            _logger.LogWarning("{Serial} rejected new order {OrderId}: order has no nodes", _config.SerialNumber, effectiveOrder.OrderId);
            _currentState.Errors.Add(new VdaError { ErrorType = "orderError", ErrorLevel = "WARNING", ErrorDescription = "Order has no nodes" });
            await PublishStateAsync(true);
            return;
        }

        if (_isCharging)
        {
            _isCharging = false;
            _currentState.BatteryState.Charging = false;
        }

        // Token thuộc order, chỉ hủy khi thay lệnh, cancel hoặc dừng khẩn.
        _actionCts?.Cancel();
        _actionCts?.Dispose();
        _actionCts = new CancellationTokenSource();
        _currentOrder = effectiveOrder;
        _currentNodeIndex = -1;
        StopMovement();

        _currentState.OrderId = effectiveOrder.OrderId;
        _currentState.OrderUpdateId = effectiveOrder.OrderUpdateId;
        _currentState.NewBaseRequest = false;
        _currentState.ActionStates.Clear();
        _currentState.EdgeStates.Clear();
        SetEdgeActionStates();

        await PublishStateAsync(true);

        await ExecuteNextNodeAsync();
    }

    private Vda5050Order TranslateIncomingOrderMapIds(Vda5050Order order)
    {
        return new Vda5050Order
        {
            HeaderId = order.HeaderId,
            Timestamp = order.Timestamp,
            Version = order.Version,
            Manufacturer = order.Manufacturer,
            SerialNumber = order.SerialNumber,
            OrderId = order.OrderId,
            OrderUpdateId = order.OrderUpdateId,
            ZoneSetId = order.ZoneSetId,
            Nodes = order.Nodes
                .Select(node => new Node
                {
                    NodeId = node.NodeId,
                    SequenceId = node.SequenceId,
                    Released = node.Released,
                    NodePosition = node.NodePosition == null
                        ? null
                        : new NodePosition
                        {
                            X = node.NodePosition.X,
                            Y = node.NodePosition.Y,
                            Theta = node.NodePosition.Theta,
                            MapId = ResolveInboundMapId(node.NodePosition.MapId)
                        },
                    Actions = node.Actions
                        .Select(CloneAction)
                        .ToList()
                })
                .OrderBy(node => node.SequenceId)
                .ToList(),
            Edges = order.Edges
                .Select(edge => new Edge
                {
                    EdgeId = edge.EdgeId,
                    SequenceId = edge.SequenceId,
                    Released = edge.Released,
                    StartNodeId = edge.StartNodeId,
                    EndNodeId = edge.EndNodeId,
                    MaxSpeed = edge.MaxSpeed,
                    Orientation = edge.Orientation,
                    OrientationType = edge.OrientationType,
                    Direction = edge.Direction,
                    RotationAllowed = edge.RotationAllowed,
                    MaxRotationSpeed = edge.MaxRotationSpeed,
                    Length = edge.Length,
                    Actions = edge.Actions
                        .Select(CloneAction)
                        .ToList(),
                    Trajectory = edge.Trajectory == null
                        ? null
                        : new Trajectory
                        {
                            Degree = edge.Trajectory.Degree,
                            KnotVector = edge.Trajectory.KnotVector.ToList(),
                            ControlPoints = edge.Trajectory.ControlPoints
                                .Select(point => new ControlPoint
                                {
                                    X = point.X,
                                    Y = point.Y,
                                    Weight = point.Weight
                                })
                                .ToList()
                        }
                })
                .OrderBy(edge => edge.SequenceId)
                .ToList()
        };
    }

    private static VdaAction CloneAction(VdaAction action)
    {
        return new VdaAction
        {
            ActionType = action.ActionType,
            ActionId = action.ActionId,
            ActionDescription = action.ActionDescription,
            BlockingType = action.BlockingType,
            ActionParameters = action.ActionParameters?
                .Select(parameter => new ActionParameter
                {
                    Key = parameter.Key,
                    Value = parameter.Value
                })
                .ToList()
        };
    }

    private async Task ApplyCompatibilityOrderUpdateAsync(Vda5050Order order)
    {
        var previousOrder = _currentOrder!;
        var previousCursorNode = TryGetCurrentTargetNode(previousOrder);
        var previousOrderCompleted = _currentNodeIndex >= previousOrder.Nodes.Count;

        if (!TryMergeOrderUpdate(previousOrder, order, out var mergedOrder))
        {
            await RequestNewBaseAsync();
            return;
        }

        if (previousCursorNode != null || previousOrderCompleted)
        {
            var nodeId = previousCursorNode?.NodeId ?? _currentState.LastNodeId;
            var sequence = previousCursorNode?.SequenceId ?? _currentState.LastNodeSequenceId;
            if (!TryFindOrderNodeIndex(mergedOrder.Nodes, nodeId, sequence, out var cursorIndex))
            {
                _logger.LogWarning("{Serial} rejected update {UpdateId} for {OrderId} because node {NodeId}/{Sequence} is missing",
                    _config.SerialNumber, order.OrderUpdateId, order.OrderId, nodeId, sequence);
                await RequestNewBaseAsync();
                return;
            }
            _currentNodeIndex = cursorIndex;
        }

        _currentOrder = mergedOrder;
        _currentState.OrderId = order.OrderId;
        _currentState.OrderUpdateId = order.OrderUpdateId;

        SetEdgeActionStates(previousOrder);

        if (_isMoving || !HasReleasedNodeAfterCursor(_currentOrder.Nodes, _currentNodeIndex))
        {
            await PublishStateAsync(true);
            return;
        }

        // ExecuteNextNodeAsync sẽ gửi trạng thái khi xe bắt đầu đi tiếp.
        _currentState.NewBaseRequest = false;
        await ExecuteNextNodeAsync();
    }

    private static Vda5050Order CloneIncomingOrder(Vda5050Order order)
        => new()
        {
            HeaderId = order.HeaderId,
            Timestamp = order.Timestamp,
            Version = order.Version,
            Manufacturer = order.Manufacturer,
            SerialNumber = order.SerialNumber,
            OrderId = order.OrderId,
            OrderUpdateId = order.OrderUpdateId,
            ZoneSetId = order.ZoneSetId,
            Nodes = order.Nodes.OrderBy(node => node.SequenceId).ToList(),
            Edges = order.Edges.OrderBy(edge => edge.SequenceId).ToList()
        };

    private async Task RequestNewBaseAsync()
    {
        _currentState.NewBaseRequest = true;
        await PublishStateAsync(true);
    }

    private bool TryMergeOrderUpdate(
        Vda5050Order currentOrder,
        Vda5050Order incomingOrder,
        out Vda5050Order mergedOrder)
    {
        mergedOrder = null!;

        if (incomingOrder.Nodes.Count == 0)
        {
            _logger.LogWarning("{Serial} rejected update {UpdateId} for {OrderId} because it has no nodes",
                _config.SerialNumber, incomingOrder.OrderUpdateId, incomingOrder.OrderId);
            return false;
        }

        var incomingNodes = incomingOrder.Nodes
            .OrderBy(node => node.SequenceId)
            .ToList();
        var firstIncomingNode = incomingNodes[0];
        var matchingAnchor = currentOrder.Nodes.FirstOrDefault(node =>
            node.SequenceId == firstIncomingNode.SequenceId &&
            NodeIdsEqual(node.NodeId, firstIncomingNode.NodeId));

        if (matchingAnchor == null)
        {
            _logger.LogWarning("{Serial} rejected update {UpdateId} for {OrderId} because it starts at unknown node {NodeId}/{Sequence}",
                _config.SerialNumber, incomingOrder.OrderUpdateId, incomingOrder.OrderId, firstIncomingNode.NodeId, firstIncomingNode.SequenceId);
            return false;
        }

        var retainedNodes = currentOrder.Nodes
            .Where(node => node.SequenceId < firstIncomingNode.SequenceId);
        var mergedNodes = retainedNodes
            .Concat(incomingNodes)
            .OrderBy(node => node.SequenceId)
            .ToList();

        if (mergedNodes.Select(node => node.SequenceId).Distinct().Count() != mergedNodes.Count)
        {
            _logger.LogWarning("{Serial} rejected update {UpdateId} for {OrderId} because node sequences repeat",
                _config.SerialNumber, incomingOrder.OrderUpdateId, incomingOrder.OrderId);
            return false;
        }

        var mergedEdges = currentOrder.Edges
            .Where(edge => edge.SequenceId < firstIncomingNode.SequenceId)
            .Concat(incomingOrder.Edges)
            .GroupBy(edge => edge.SequenceId)
            .Select(group => group.Last())
            .OrderBy(edge => edge.SequenceId)
            .ToList();

        mergedOrder = new Vda5050Order
        {
            HeaderId = incomingOrder.HeaderId,
            Timestamp = incomingOrder.Timestamp,
            Version = incomingOrder.Version,
            Manufacturer = incomingOrder.Manufacturer,
            SerialNumber = incomingOrder.SerialNumber,
            OrderId = incomingOrder.OrderId,
            OrderUpdateId = incomingOrder.OrderUpdateId,
            ZoneSetId = incomingOrder.ZoneSetId,
            Nodes = mergedNodes,
            Edges = mergedEdges
        };
        return true;
    }

    private Node? TryGetCurrentTargetNode(Vda5050Order order)
    {
        if (_currentNodeIndex < 0 || _currentNodeIndex >= order.Nodes.Count) return null;

        return order.Nodes[_currentNodeIndex];
    }

    private void PauseMovement()
    {
        _isMoving = false;
        _currentSpeed = 0.0;
        _currentState.Driving = false;
        ZeroStoppedVelocities();
        StopVisualizationTimer();
    }

    private void StopMovement()
    {
        PauseMovement();
        _isRotating = false;
        _isReversing = false;
        _arrivalTheta = null;
        _targetTheta = _currentTheta;
        _currentMovementBlocker = null;
        _activeTrajectoryPoints = null;
        _currentTrajectorySegmentIndex = 0;
        _currentEdgeMaxSpeed = 0.0;
    }

    private static bool TryFindOrderNodeIndex(
        IReadOnlyList<Node> nodes,
        string? nodeId,
        int sequenceId,
        out int index)
    {
        index = -1;
        if (string.IsNullOrWhiteSpace(nodeId)) return false;

        index = nodes
            .Select((node, idx) => new { node, idx })
            .Where(entry => entry.node.SequenceId == sequenceId &&
                            NodeIdsEqual(entry.node.NodeId, nodeId))
            .Select(entry => entry.idx)
            .DefaultIfEmpty(-1)
            .First();
        return index >= 0;
    }

    private static bool HasReleasedNodeAfterCursor(
        IReadOnlyList<Node> nodes,
        int cursor)
    {
        var nextIndex = cursor + 1;
        return nextIndex >= 0 &&
               nextIndex < nodes.Count &&
               nodes[nextIndex].Released;
    }

    private static Edge? FindEdgeOccurrence(
        IReadOnlyList<Edge> edges,
        Node startNode,
        Node endNode)
    {
        return edges.FirstOrDefault(edge =>
            NodeIdsEqual(edge.StartNodeId, startNode.NodeId) && NodeIdsEqual(edge.EndNodeId, endNode.NodeId) &&
            EdgeSequenceMatchesOccurrence(edge.SequenceId, startNode.SequenceId, endNode.SequenceId));
    }

    private static bool EdgeSequenceMatchesOccurrence(int edgeSequenceId, int startSequenceId, int endSequenceId)
        => edgeSequenceId > startSequenceId && edgeSequenceId < endSequenceId ||
           endSequenceId <= startSequenceId + 1 &&
           (edgeSequenceId == startSequenceId + 1 || edgeSequenceId == startSequenceId);

    private static bool NodeIdsEqual(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left) &&
           !string.IsNullOrWhiteSpace(right) &&
           string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private async Task ExecuteNextNodeAsync()
    {
        if (_currentOrder == null || _currentOrder.Nodes.Count == 0) return;

        _currentNodeIndex++;

        if (_currentNodeIndex >= _currentOrder.Nodes.Count)
        {
            _logger.LogInformation("{Serial} completed order {OrderId}", _config.SerialNumber, _currentOrder.OrderId);

            StopMovement();
            await PublishStateAsync(true);
            return;
        }

        var node = _currentOrder.Nodes[_currentNodeIndex];

        if (!node.Released)
        {
            // Xe đợi ACS mở thêm đường mà không yêu cầu base mới.
            PauseMovement();
            await PublishStateAsync(true);

            _currentNodeIndex--;
            return;
        }

        _currentState.NewBaseRequest = false;

        if (node.NodePosition != null)
        {
            var previousNode = _currentNodeIndex > 0 ? _currentOrder.Nodes[_currentNodeIndex - 1] : null;
            _prevNodeId = previousNode?.NodeId ?? string.Empty;
            var orderEdge = GetCurrentEdge();

            if (previousNode != null && orderEdge == null)
            {
                _logger.LogError("{Serial} cannot run {OrderId} because the edge from {From}/{Start} to {To}/{End} is missing",
                    _config.SerialNumber, _currentOrder.OrderId, previousNode.NodeId, previousNode.SequenceId, node.NodeId, node.SequenceId);
                _currentNodeIndex--;
                _currentState.NewBaseRequest = true;
                PauseMovement();
                await PublishStateAsync(true);
                return;
            }

            PrepareMovement(node, orderEdge);

            if (_pauseLatched || _currentState.Paused || _currentState.Errors.Count > 0)
            {
                if (_pauseLatched || _currentState.Paused)
                {
                    _pauseLatched = true;
                    _currentState.Paused = true;
                }
                PauseMovement();
                _currentNodeIndex--;
                await PublishStateAsync(true);
                return;
            }

            bool wasDriving = _currentState.Driving;
            _isMoving = true;
            _currentState.Driving = true;
            SetEdgeActions(orderEdge, "RUNNING");

            // Qua node trung gian, chỉ giảm tốc khi chặng mới giới hạn thấp hơn.
            _currentEdgeMaxSpeed = orderEdge?.MaxSpeed ?? 0.0;
            var limit = _currentEdgeMaxSpeed > 0 ? Math.Min(_currentEdgeMaxSpeed, _movementConfig.MaxSpeed) : _movementConfig.MaxSpeed;
            _currentSpeed = Math.Min(_currentSpeed, Math.Max(0.0, limit));

            StartVisualizationTimer();

            // Xe đã chạy qua node trung gian thì bản tin định kỳ sẽ cập nhật chặng tiếp.
            if (!wasDriving) await PublishStateAsync(true);
        }
        else
        {
            FinishEdgeActions();
            await ExecuteNodeActionsAsync(node);
            await ExecuteNextNodeAsync();
        }
    }

    private bool HasRunningNodeLoadAction()
        => _currentState.ActionStates.Any(action =>
            action.ActionStatus is "WAITING" or "INITIALIZING" or "RUNNING" or "PAUSED" &&
            action.ActionType is not null &&
            (action.ActionType.Equals("pick", StringComparison.OrdinalIgnoreCase) ||
             action.ActionType.Equals("drop", StringComparison.OrdinalIgnoreCase) ||
             action.ActionType.Equals("lift", StringComparison.OrdinalIgnoreCase) ||
             action.ActionType.Equals("lower", StringComparison.OrdinalIgnoreCase)));

    private async Task ExecuteNodeActionsAsync(Node node)
    {
        if (node.Actions == null || node.Actions.Count == 0) return;
        foreach (var action in node.Actions) await ExecuteActionAsync(action);
    }

    private Edge? FindOrderEdge(Node startNode, Node endNode)
    {
        if (_currentOrder == null) return null;

        return FindEdgeOccurrence(_currentOrder.Edges, startNode, endNode);
    }

    private async Task ProcessInstantActionsAsync(Vda5050InstantActions instantActions)
    {
        foreach (var action in instantActions.Actions)
        {
            var normalizedActionType = NormalizeInstantActionType(action.ActionType);
            if (normalizedActionType == InstantActionType.CancelOrder && (PendingCancel is not null || IsRepeatCancel(action))) continue;

            var actionState = new ActionState
            {
                ActionId = action.ActionId,
                ActionType = normalizedActionType == InstantActionType.CancelOrder ? normalizedActionType : action.ActionType,
                ActionStatus = "RUNNING"
            };
            _currentState.ActionStates.Add(actionState);

            try
            {
                switch (normalizedActionType)
                {
                    case InstantActionType.StartPause:
                        // Pause chỉ dừng chuyển động, giữ token pick/drop.
                        _pauseLatched = true;
                        _currentState.Paused = true;
                        PauseMovement();
                        actionState.ActionStatus = "FINISHED";
                        break;

                    case InstantActionType.StopPause:
                        _pauseLatched = false;
                        _currentState.Paused = false;
                        await TryResumeMovementAsync();
                        actionState.ActionStatus = "FINISHED";
                        break;

                    case InstantActionType.CancelOrder:
                        // Nếu xe còn đang chạy, tick tới node sẽ kết thúc cancel trước khi chạy action của node.
                        if (!_config.CancelOrder.StopAtNextNode || !_isMoving || _currentOrder is null) FinishCancel(actionState);
                        break;

                    case InstantActionType.StartCharging:
                        _isCharging = true;
                        _currentState.BatteryState.Charging = true;
                        _currentState.OperatingMode = "AUTOMATIC";
                        // Chỉ tính thời gian sạc từ khi nhận lệnh.
                        _lastIdleDrainTime = _timeProvider.GetUtcNow().UtcDateTime;
                        actionState.ActionStatus = "FINISHED";
                        break;

                    case InstantActionType.InitPosition:
                        if (!TryGetActionParameterDouble(action, "x", out var initializedX) ||
                            !TryGetActionParameterDouble(action, "y", out var initializedY) ||
                            !TryGetActionParameterDouble(action, "theta", out var initializedTheta) ||
                            string.IsNullOrWhiteSpace(GetActionParameterText(action, "mapId")))
                        {
                            throw new InvalidOperationException(
                                "initPosition requires numeric x, y, theta and a non-empty mapId");
                        }

                        var initializedMapId = GetActionParameterText(action, "mapId")!;
                        var initializedLastNodeId = GetActionParameterText(action, "lastNodeId");
                        if (PendingCancel is { } pending)
                        {
                            FinishCancel(pending);
                            _currentState.ActionStates.Add(actionState);
                        }
                        else if (_currentOrder != null) ClearEdgeActions(_currentOrder);
                        ApplyInitializedPositionInternal(
                            initializedX,
                            initializedY,
                            initializedTheta,
                            ResolveInboundMapId(initializedMapId),
                            initializedLastNodeId);
                        actionState.ActionStatus = "FINISHED";
                        actionState.ResultDescription = "Position initialized";
                        break;

                    case InstantActionType.Pick:
                    case InstantActionType.Lift:
                        _hasLoad = true;
                        var loadIdPick = GetActionParameterString(action, "loadId") ?? $"LOAD_{_timeProvider.GetUtcNow().UtcDateTime.Ticks}";
                        if (GetActionParameterBool(action, "simLoadMismatch"))
                        {
                            loadIdPick = $"MISMATCH_{_timeProvider.GetUtcNow().UtcDateTime.Ticks}";
                        }
                        _currentState.Loads.Add(new Load
                        {
                            LoadId = loadIdPick,
                            LoadType = GetActionParameterString(action, "loadType") ?? "pallet",
                            LoadPosition = GetActionParameterString(action, "loadPosition") ?? "center",
                            Weight = 100.0
                        });
                        actionState.ActionStatus = "FINISHED";
                        break;

                    case InstantActionType.Drop:
                    case InstantActionType.Lower:
                        _hasLoad = false;
                        var loadIdDrop = GetActionParameterString(action, "loadId");
                        if (!string.IsNullOrEmpty(loadIdDrop)) _currentState.Loads.RemoveAll(l => l.LoadId == loadIdDrop);
                        else
                        {
                            _currentState.Loads.Clear();
                        }
                        actionState.ActionStatus = "FINISHED";
                        break;

                    default:
                        _logger.LogWarning("{Serial} rejected unknown action {ActionType}",
                            _config.SerialNumber, action.ActionType);
                        actionState.ActionStatus = "FAILED";
                        actionState.ResultDescription = $"Unsupported instant action type '{action.ActionType}'";
                        break;
                }
            }
            catch (Exception ex)
            {
                actionState.ActionStatus = "FAILED";
                actionState.ResultDescription = ex.Message;
                _logger.LogError(ex, "{Serial} failed instant action {ActionType}", _config.SerialNumber, action.ActionType);
            }
        }

        await PublishStateAsync(true);
    }

    private static bool TryGetActionParameterDouble(VdaAction action, string key, out double value)
    {
        value = 0;
        var raw = action.ActionParameters?
            .FirstOrDefault(parameter => string.Equals(parameter.Key, key, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        var parsed = raw switch
        {
            JsonElement { ValueKind: JsonValueKind.Number } element when element.TryGetDouble(out var number) => number,
            JsonElement { ValueKind: JsonValueKind.String } element when double.TryParse(
                element.GetString(),
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number) => number,
            string text when double.TryParse(
                text,
                NumberStyles.Float,
                CultureInfo.InvariantCulture,
                out var number) => number,
            IConvertible convertible => TryConvertDouble(convertible),
            _ => null
        };

        if (!parsed.HasValue || !double.IsFinite(parsed.Value)) return false;

        value = parsed.Value;
        return true;
    }

    private static double? TryConvertDouble(IConvertible value)
    {
        try
        {
            return Convert.ToDouble(value, CultureInfo.InvariantCulture);
        }
        catch (Exception ex) when (ex is FormatException or InvalidCastException or OverflowException)
        {
            return null;
        }
    }

    private static string? GetActionParameterText(VdaAction action, string key)
    {
        var raw = action.ActionParameters?
            .FirstOrDefault(parameter => string.Equals(parameter.Key, key, StringComparison.OrdinalIgnoreCase))
            ?.Value;

        return raw switch
        {
            JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
            JsonElement element when element.ValueKind is not JsonValueKind.Null and not JsonValueKind.Undefined => element.ToString(),
            IFormattable formattable => formattable.ToString(null, CultureInfo.InvariantCulture),
            _ => raw?.ToString()
        };
    }

    private static string NormalizeInstantActionType(string? actionType)
    {
        if (string.IsNullOrWhiteSpace(actionType)) return string.Empty;

        var trimmed = actionType.Trim();
        if (trimmed.Equals("pause", StringComparison.OrdinalIgnoreCase)) return InstantActionType.StartPause;
        if (trimmed.Equals("resume", StringComparison.OrdinalIgnoreCase)) return InstantActionType.StopPause;
        if (trimmed.Equals(InstantActionType.CancelOrder, StringComparison.OrdinalIgnoreCase)) return InstantActionType.CancelOrder;
        if (trimmed.Equals(InstantActionType.StartCharging, StringComparison.OrdinalIgnoreCase)) return InstantActionType.StartCharging;
        if (trimmed.Equals(InstantActionType.InitPosition, StringComparison.OrdinalIgnoreCase) ||
            trimmed.Equals(InstantActionType.InitializePosition, StringComparison.OrdinalIgnoreCase))
            return InstantActionType.InitPosition;
        if (trimmed.Equals(InstantActionType.StartPause, StringComparison.OrdinalIgnoreCase)) return InstantActionType.StartPause;
        if (trimmed.Equals(InstantActionType.StopPause, StringComparison.OrdinalIgnoreCase)) return InstantActionType.StopPause;
        if (trimmed.Equals(InstantActionType.Pick, StringComparison.OrdinalIgnoreCase)) return InstantActionType.Pick;
        if (trimmed.Equals(InstantActionType.Drop, StringComparison.OrdinalIgnoreCase)) return InstantActionType.Drop;
        if (trimmed.Equals(InstantActionType.Lift, StringComparison.OrdinalIgnoreCase)) return InstantActionType.Lift;
        if (trimmed.Equals(InstantActionType.Lower, StringComparison.OrdinalIgnoreCase)) return InstantActionType.Lower;

        return trimmed;
    }

    private ActionState? PendingCancel => _config.CancelOrder.StopAtNextNode
        ? _currentState.ActionStates.FirstOrDefault(a => a.ActionStatus == "RUNNING" &&
            string.Equals(a.ActionType, InstantActionType.CancelOrder, StringComparison.OrdinalIgnoreCase))
        : null;

    // MQTT có thể giao lại cùng cancel sau khi xe đã dừng. Giữ nguyên bằng chứng lần hủy đầu tiên.
    private bool IsRepeatCancel(VdaAction action)
        => _currentOrder is null && _currentState.ActionStates.Any(a => a.ActionStatus == "FINISHED" &&
            a.ActionId == action.ActionId && string.Equals(a.ActionType, InstantActionType.CancelOrder, StringComparison.OrdinalIgnoreCase));

    private bool CanReportEdgeActions => _config.CancelOrder.EdgeActions != EdgeActionOnCancel.Clear;

    private static HashSet<string> GetEdgeActionIds(Vda5050Order order)
        => order.Edges.SelectMany(e => e.Actions).Select(a => a.ActionId).ToHashSet(StringComparer.OrdinalIgnoreCase);

    private void ClearEdgeActions(Vda5050Order order)
    {
        if (!CanReportEdgeActions) return;
        var ids = GetEdgeActionIds(order);
        _currentState.ActionStates.RemoveAll(a => ids.Contains(a.ActionId));
    }

    private Edge? GetCurrentEdge()
    {
        if (_currentOrder == null || _currentNodeIndex <= 0 || _currentNodeIndex >= _currentOrder.Nodes.Count) return null;
        return FindOrderEdge(_currentOrder.Nodes[_currentNodeIndex - 1], _currentOrder.Nodes[_currentNodeIndex]);
    }

    // Khi nối tuyến, ACS có thể thay actionId trên đoạn chưa đi.
    private void SetEdgeActionStates(Vda5050Order? previousOrder = null)
    {
        if (!CanReportEdgeActions || _currentOrder is null) return;
        if (previousOrder != null) ClearEdgeActions(previousOrder);

        var current = GetCurrentEdge();
        var completed = _currentNodeIndex >= _currentOrder.Nodes.Count;
        foreach (var edge in _currentOrder.Edges)
        {
            if (!edge.Released || edge.Actions.Count == 0) continue;
            var status = completed || edge.SequenceId < current?.SequenceId ? "FINISHED" : "WAITING";
            if (edge == current) status = _isMoving || _currentState.Paused ? "RUNNING" : "FINISHED";
            SetEdgeActions(edge, status);
        }
    }

    // Chỉ báo trạng thái mô phỏng, không điều khiển cảm biến.
    private void SetEdgeActions(Edge? edge, string status)
    {
        if (!CanReportEdgeActions || edge is not { Released: true }) return;
        foreach (var action in edge.Actions) UpsertActionState(action, status);
    }

    private void FinishEdgeActions()
    {
        if (CanReportEdgeActions) SetEdgeActions(GetCurrentEdge(), "FINISHED");
    }

    private void FinishCancel(ActionState cancel)
    {
        var order = _currentOrder;
        var options = _config.CancelOrder;
        var edgeActions = new List<ActionState>();
        if (CanReportEdgeActions && order != null)
        {
            var ids = GetEdgeActionIds(order);
            foreach (var action in _currentState.ActionStates)
            {
                if (!ids.Contains(action.ActionId) || action.ActionStatus is "FINISHED" or "FAILED") continue;
                if (options.EdgeActions == EdgeActionOnCancel.Fail) action.ActionStatus = "FAILED";
                edgeActions.Add(action);
            }
        }

        ClearMissionState();
        if (options.KeepOrderId && order != null)
        {
            _currentState.OrderId = order.OrderId;
            _currentState.OrderUpdateId = order.OrderUpdateId;
        }
        cancel.ActionStatus = "FINISHED";
        cancel.ResultDescription = "Order cancelled";
        _currentState.ActionStates.AddRange(edgeActions);
        _currentState.ActionStates.Add(cancel);
    }

    // Giữ vị trí và LastNodeId để xe báo đúng điểm dừng khi kết nối lại.
    private void ClearMissionState()
    {
        ClearNavigation();
        _currentState.OrderId = "";
        _currentState.OrderUpdateId = 0;
        _pauseLatched = false;
        _currentState.Paused = false;
        _currentState.ActionStates.Clear();
        _actionCts?.Cancel();
        _actionCts = null;
    }

    private void ClearNavigation()
    {
        StopMovement();
        _currentOrder = null;
        _currentNodeIndex = -1;
        _prevNodeId = string.Empty;
        _currentState.NodeStates.Clear();
        _currentState.EdgeStates.Clear();
        _currentState.NewBaseRequest = false;
    }

    private bool IsManualOperatingMode() =>
        string.Equals(_currentState.OperatingMode, "MANUAL", StringComparison.OrdinalIgnoreCase);

    private async Task<bool> SetOperatingModeInternalAsync(string mode)
    {
        var normalized = NormalizeOperatingMode(mode);
        if (string.Equals(_currentState.OperatingMode, normalized, StringComparison.OrdinalIgnoreCase)) return true;

        _currentState.OperatingMode = normalized;

        if (IsManualOperatingMode()) ClearMissionState();
        _logger.LogInformation("{Serial} switched to {Mode}", _config.SerialNumber, normalized);

        await PublishStateAsync(true);
        return true;
    }

    private async Task ClearOrderStateInternalAsync()
    {
        _currentState.OrderId = "";
        _currentState.OrderUpdateId = 0;
        await PublishStateAsync(true);
    }

    private static string NormalizeOperatingMode(string? mode)
    {
        if (string.IsNullOrWhiteSpace(mode)) return "AUTOMATIC";

        var trimmed = mode.Trim();
        if (trimmed.Equals("MANUAL", StringComparison.OrdinalIgnoreCase)) return "MANUAL";
        if (trimmed.Equals("SEMIAUTOMATIC", StringComparison.OrdinalIgnoreCase)) return "SEMIAUTOMATIC";
        if (trimmed.Equals("SERVICE", StringComparison.OrdinalIgnoreCase)) return "SERVICE";
        if (trimmed.Equals("TEACHIN", StringComparison.OrdinalIgnoreCase)) return "TEACHIN";
        return "AUTOMATIC";
    }

    private async Task TryResumeMovementAsync()
    {
        if (_currentOrder is null || _currentNodeIndex < 0 || HasRunningNodeLoadAction()) return;
        if (_pauseLatched || _currentState.Paused || _currentState.Errors.Count > 0) return;
        if (_currentState.SafetyState?.EStop is not (null or "NONE")) return;
        var distance = Math.Abs(_targetX - _currentX) + Math.Abs(_targetY - _currentY);
        if (_isMoving || PendingCancel is not null || (_currentNodeIndex < _currentOrder.Nodes.Count && distance > _movementConfig.Tolerance))
        {
            _isMoving = true;
            _currentState.Driving = true;
            StartVisualizationTimer();
            return;
        }
        await ExecuteNextNodeAsync();
    }
}
