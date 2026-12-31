using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Trạng thái runtime của AGV mà tracker cần để đối chiếu hành vi fleet với state thực tế.</summary>
public sealed record AgvRuntimeInfo(
    string OperatingMode,
    bool PositionInitialized,
    bool HasPendingOrder,
    string OrderId,
    int OrderUpdateId,
    string LastNodeId,
    int LastNodeSequenceId)
{
    public static readonly AgvRuntimeInfo Unknown = new("AUTOMATIC", true, false, "", 0, "", 0);
}

/// <summary>
/// Theo dõi chuỗi order/instantActions ACS gửi cho MỘT AGV và phát finding VDA5050 2.0.
/// Chỉ quan sát (không thay đổi hành vi actor), thread-safe vì gọi từ MQTT callback.
/// </summary>
public sealed class OrderConformanceTracker
{
    private const int MaxSeenInstantActionIds = 512;
    public const double NewBaseTimeoutSeconds = 10;

    private readonly object _gate = new();
    private readonly string _serialNumber;
    private readonly string _manufacturer;
    private readonly string _expectedVersionPrefix;
    private readonly Func<AgvRuntimeInfo>? _runtimeInfoProvider;

    private long? _lastOrderHeaderId;
    private string? _lastOrderHeaderOrderId;
    private int? _lastOrderHeaderUpdateId;
    private long? _lastInstantHeaderId;
    private Vda5050Order? _currentOrder;
    private readonly HashSet<string> _cancelledOrderIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _seenInstantActionIds = new(StringComparer.Ordinal);
    private readonly Queue<string> _seenInstantActionOrder = new();
    private readonly HashSet<string> _decisionAnchorReportedOrderIds = new(StringComparer.Ordinal);
    private readonly HashSet<string> _updateBeforeLastNodeReportedOrderIds = new(StringComparer.Ordinal);
    private DateTime? _pendingRejectRaisedAt;
    private string? _pendingRejectOrderId;
    private int _pendingRejectUpdateId;
    private string? _pendingRejectSignature;
    private bool _pendingRejectTimedOut;

    public OrderConformanceTracker(
        string serialNumber,
        string manufacturer,
        string expectedVersionPrefix = Vda5050ConformanceChecks.ExpectedVersionPrefix,
        Func<AgvRuntimeInfo>? runtimeInfoProvider = null)
    {
        _serialNumber = serialNumber;
        _manufacturer = manufacturer;
        _expectedVersionPrefix = expectedVersionPrefix;
        _runtimeInfoProvider = runtimeInfoProvider;
    }

    public IReadOnlyList<ConformanceFinding> OnOrderMessage(string topic, Vda5050Order order, DateTime observedAtUtc)
    {
        var findings = new List<ConformanceFinding>();
        lock (_gate)
        {
            CheckTopicIdentity(topic, "order", order.Manufacturer, order.SerialNumber, order,
                observedAtUtc, findings, "VDA-ORD-TOPIC");
            var runtimeInfo = _runtimeInfoProvider?.Invoke();
            CheckRuntimeOrderContext(order, runtimeInfo, observedAtUtc, findings);

            var duplicateRetransmission = CheckHeaderId(
                ref _lastOrderHeaderId, order.HeaderId,
                order.OrderId, order.OrderUpdateId,
                order, observedAtUtc, findings, "VDA-ORD-HEADER");

            findings.AddRange(Vda5050ConformanceChecks.ValidateOrder(order, observedAtUtc, _expectedVersionPrefix));

            if (duplicateRetransmission)
            {
                // QoS redelivery: cùng headerId + cùng orderId/updateId, không chạy lại lifecycle.
                return findings;
            }

            _lastOrderHeaderOrderId = order.OrderId;
            _lastOrderHeaderUpdateId = order.OrderUpdateId;

            ApplyOrderLifecycle(order, runtimeInfo, observedAtUtc, findings);
        }

        return findings;
    }

    public IReadOnlyList<ConformanceFinding> OnInstantActionsMessage(
        string topic,
        Vda5050InstantActions instantActions,
        DateTime observedAtUtc)
    {
        var findings = new List<ConformanceFinding>();
        lock (_gate)
        {
            CheckTopicIdentity(topic, "instantActions", instantActions.Manufacturer, instantActions.SerialNumber,
                null, observedAtUtc, findings, "VDA-IA-TOPIC");

            var duplicateRetransmission = CheckInstantHeaderId(
                ref _lastInstantHeaderId, instantActions.HeaderId, instantActions, observedAtUtc, findings);

            var activeActionIds = CollectActiveOrderActionIds();
            findings.AddRange(Vda5050ConformanceChecks.ValidateInstantActions(
                instantActions, observedAtUtc, _expectedVersionPrefix, activeActionIds));

            if (duplicateRetransmission) return findings;

            var hasCancel = false;
            foreach (var action in instantActions.Actions ?? [])
            {
                if (action is null || string.IsNullOrWhiteSpace(action.ActionType)) continue;
                if (action.ActionType.Trim().Equals("cancelOrder", StringComparison.OrdinalIgnoreCase))
                    hasCancel = true;

                var actionId = action.ActionId?.Trim();
                if (string.IsNullOrWhiteSpace(actionId)) continue;
                if (_seenInstantActionIds.Contains(actionId))
                {
                    findings.Add(CreateFinding("VDA-IA-ACTION-REPEAT", "WARNING",
                        $"actionId '{actionId}' đã xuất hiện trong instantActions trước đó",
                        null, observedAtUtc, expected: "actionId mới cho instant action mới", actual: actionId));
                }
                else
                {
                    _seenInstantActionIds.Add(actionId);
                    _seenInstantActionOrder.Enqueue(actionId);
                    while (_seenInstantActionOrder.Count > MaxSeenInstantActionIds)
                        _seenInstantActionIds.Remove(_seenInstantActionOrder.Dequeue());
                }
            }

            if (hasCancel)
            {
                if (_currentOrder is { OrderId.Length: > 0 })
                {
                    _cancelledOrderIds.Add(_currentOrder.OrderId);
                    _currentOrder = null;
                }
                else
                {
                    findings.Add(CreateFinding("VDA-IA-CANCEL-NO-ORDER", "WARNING",
                        "cancelOrder được gửi khi AGV không có order đang chạy",
                        null, observedAtUtc, expected: "AGV đang có order", actual: "không có order"));
                }
            }
        }

        return findings;
    }

    /// <summary>AGV vừa reject order/update và đang chờ ACS gửi base/update mới đúng luật.</summary>
    public void OnAgvRejectedOrder(Vda5050Order order, string reason, DateTime observedAtUtc)
    {
        lock (_gate)
        {
            _pendingRejectRaisedAt = observedAtUtc;
            _pendingRejectOrderId = order.OrderId?.Trim() ?? string.Empty;
            _pendingRejectUpdateId = order.OrderUpdateId;
            _pendingRejectSignature = ComputeOrderSignature(order);
            _pendingRejectTimedOut = false;
        }
    }

    /// <summary>Gọi định kỳ (mỗi lần publish state): báo timeout nếu ACS không gửi base mới sau reject.</summary>
    public IReadOnlyList<ConformanceFinding> CheckPendingTimeouts(DateTime observedAtUtc)
    {
        var findings = new List<ConformanceFinding>();
        lock (_gate)
        {
            if (_pendingRejectRaisedAt is null || _pendingRejectTimedOut) return findings;
            var elapsed = (observedAtUtc - _pendingRejectRaisedAt.Value).TotalSeconds;
            if (elapsed < NewBaseTimeoutSeconds) return findings;

            _pendingRejectTimedOut = true;
            findings.Add(new ConformanceFinding
            {
                RuleId = "VDA-AGV-NEWBASE-TIMEOUT",
                Severity = "WARNING",
                Message = $"AGV đã reject order/update {_pendingRejectOrderId}#{_pendingRejectUpdateId} nhưng ACS chưa gửi base/update mới sau {NewBaseTimeoutSeconds:F0}s",
                OrderId = _pendingRejectOrderId,
                OrderUpdateId = _pendingRejectUpdateId,
                Expected = $"base mới (orderUpdateId > {_pendingRejectUpdateId}) hoặc order mới",
                Actual = "chưa nhận được",
                ObservedAtUtc = observedAtUtc
            });
        }

        return findings;
    }

    public IReadOnlyList<ConformanceFinding> OnMalformedMessage(
        string topicType,
        string error,
        DateTime observedAtUtc)
    {
        return
        [
            CreateFinding("VDA-MSG-JSON", "ERROR",
                $"Payload {topicType} không deserialize được: {error}",
                null, observedAtUtc, expected: "JSON VDA5050 hợp lệ", actual: error)
        ];
    }

    private void CheckPendingRejectionResolution(
        Vda5050Order order,
        string orderId,
        int updateId,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        if (_pendingRejectRaisedAt is null || string.IsNullOrEmpty(_pendingRejectOrderId)) return;

        if (!string.Equals(orderId, _pendingRejectOrderId, StringComparison.Ordinal))
        {
            // Order mới (orderUpdateId=0) thay thế order cũ sau reject — coi như master đã xử lý.
            if (updateId == 0) _pendingRejectRaisedAt = null;
            return;
        }

        var signature = ComputeOrderSignature(order);
        if (updateId < _pendingRejectUpdateId ||
            (updateId == _pendingRejectUpdateId &&
             string.Equals(signature, _pendingRejectSignature, StringComparison.Ordinal)))
        {
            findings.Add(CreateFinding("VDA-ORD-RESEND-REJECTED", "ERROR",
                $"ACS gửi lại order/update đã bị AGV reject: {orderId}#{updateId}",
                order, observedAtUtc,
                expected: $"updateId > {_pendingRejectUpdateId} hoặc nội dung mới",
                actual: $"{orderId}#{updateId} (giống message đã reject)"));
        }
        else
        {
            // updateId cao hơn hoặc nội dung đã sửa: master đã phản hồi.
            _pendingRejectRaisedAt = null;
            _pendingRejectTimedOut = false;
        }
    }

    private static string ComputeOrderSignature(Vda5050Order order)
    {
        var canonical = JsonSerializer.Serialize(order);
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)));
    }

    private void CheckRuntimeOrderContext(
        Vda5050Order order,
        AgvRuntimeInfo? runtime,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        if (runtime is null) return;

        if (!string.Equals(runtime.OperatingMode, "AUTOMATIC", StringComparison.OrdinalIgnoreCase))
            findings.Add(FindingForOrder(order, "VDA-ORD-MODE", "WARNING",
                $"Order gửi khi AGV đang operatingMode={runtime.OperatingMode}",
                observedAtUtc, expected: "AUTOMATIC", actual: runtime.OperatingMode));

        if (!runtime.PositionInitialized)
            findings.Add(FindingForOrder(order, "VDA-ORD-POSITION-UNINIT", "WARNING",
                "Order gửi khi AGV chưa positionInitialized",
                observedAtUtc, expected: "positionInitialized=true", actual: "false"));
    }

    private void ApplyOrderLifecycle(
        Vda5050Order order,
        AgvRuntimeInfo? runtime,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var orderId = order.OrderId?.Trim() ?? string.Empty;
        var updateId = order.OrderUpdateId;

        CheckPendingRejectionResolution(order, orderId, updateId, observedAtUtc, findings);

        if (_cancelledOrderIds.Contains(orderId))
        {
            if (updateId == 0)
            {
                // Master dùng lại orderId cũ cho order mới — chấp nhận, bỏ đánh dấu cancelled.
                _cancelledOrderIds.Remove(orderId);
            }
            else
            {
                findings.Add(CreateFinding("VDA-ORD-AFTER-CANCEL", "ERROR",
                    $"Order {orderId} đã bị cancelOrder nhưng vẫn nhận orderUpdateId={updateId}",
                    order, observedAtUtc, expected: "không gửi tiếp update cho order đã cancel",
                    actual: $"{orderId}#{updateId}"));
                return;
            }
        }

        if (_currentOrder is null)
        {
            if (updateId != 0)
            {
                findings.Add(CreateFinding("VDA-ORD-NEW-UPDATEID", "ERROR",
                    $"Order mới {orderId} phải có orderUpdateId=0 (đang là {updateId})",
                    order, observedAtUtc, expected: "0", actual: updateId.ToString()));
            }

            _currentOrder = Clone(order);
            return;
        }

        if (!string.Equals(_currentOrder.OrderId, orderId, StringComparison.Ordinal))
        {
            if (runtime is { HasPendingOrder: true } &&
                !string.IsNullOrWhiteSpace(runtime.OrderId) &&
                !string.Equals(runtime.OrderId, orderId, StringComparison.Ordinal))
            {
                findings.Add(CreateFinding("VDA-ORD-NEW-WHILE-ACTIVE", "ERROR",
                    $"Order mới {orderId} gửi khi AGV vẫn đang thực thi order {runtime.OrderId} (chưa cancelOrder/chưa xong)",
                    order, observedAtUtc,
                    expected: "cancelOrder hoặc đợi order cũ hoàn thành trước khi gửi order mới",
                    actual: $"active={runtime.OrderId}, new={orderId}"));
            }

            if (updateId != 0)
            {
                findings.Add(CreateFinding("VDA-ORD-NEW-UPDATEID", "ERROR",
                    $"Order mới {orderId} (khác order hiện tại {_currentOrder.OrderId}) phải có orderUpdateId=0 (đang là {updateId})",
                    order, observedAtUtc, expected: "0", actual: updateId.ToString()));
            }

            _decisionAnchorReportedOrderIds.Remove(orderId);
            _updateBeforeLastNodeReportedOrderIds.Remove(orderId);
            _currentOrder = Clone(order);
            return;
        }

        // Cùng orderId: đây là order update.
        if (updateId <= _currentOrder.OrderUpdateId)
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATEID-NOT-NEWER", "ERROR",
                $"orderUpdateId={updateId} không lớn hơn updateId hiện tại {_currentOrder.OrderUpdateId}",
                order, observedAtUtc,
                expected: $"> {_currentOrder.OrderUpdateId}", actual: updateId.ToString()));
            return;
        }

        if (updateId != _currentOrder.OrderUpdateId + 1)
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATEID-GAP", "ERROR",
                $"orderUpdateId nhảy từ {_currentOrder.OrderUpdateId} lên {updateId} (phải tăng 1)",
                order, observedAtUtc,
                expected: (_currentOrder.OrderUpdateId + 1).ToString(), actual: updateId.ToString()));
        }

        var incomingNodes = (order.Nodes ?? []).Where(n => n is not null).OrderBy(n => n.SequenceId).ToList();
        var anchor = incomingNodes.FirstOrDefault();
        if (anchor is null) return;

        var anchorInCurrent = (_currentOrder.Nodes ?? [])
            .FirstOrDefault(n => n is not null &&
                                 n.SequenceId == anchor.SequenceId &&
                                 NodeIdsEqual(n.NodeId, anchor.NodeId));
        if (anchorInCurrent is null)
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATE-ANCHOR", "ERROR",
                $"Update không bắt đầu tại node thuộc order hiện tại: anchor={anchor.NodeId}/{anchor.SequenceId}",
                order, observedAtUtc,
                expected: "nodeId/sequenceId có trong order hiện tại",
                actual: $"{anchor.NodeId}/{anchor.SequenceId}"));
            return;
        }

        // VDA5050 quy tắc 7: first node của update phải là decision point = node released cuối của base hiện tại.
        var decisionNode = (_currentOrder.Nodes ?? [])
            .Where(n => n is not null && n.Released)
            .OrderBy(n => n.SequenceId)
            .LastOrDefault();
        if (decisionNode is not null && anchor.SequenceId != decisionNode.SequenceId &&
            _decisionAnchorReportedOrderIds.Add(orderId))
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATE-ANCHOR-DECISION", "WARNING",
                $"Update bắt đầu tại node {anchor.NodeId}/{anchor.SequenceId}, không phải decision point (node released cuối) {decisionNode.NodeId}/{decisionNode.SequenceId}",
                order, observedAtUtc,
                expected: $"{decisionNode.NodeId}/{decisionNode.SequenceId}",
                actual: $"{anchor.NodeId}/{anchor.SequenceId}"));
        }

        if (runtime is { LastNodeSequenceId: > 0 } && anchor.SequenceId < runtime.LastNodeSequenceId &&
            _updateBeforeLastNodeReportedOrderIds.Add(orderId))
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATE-BEFORE-LASTNODE", "ERROR",
                $"Update bắt đầu tại node seq {anchor.SequenceId}, trước lastNode đã đi {runtime.LastNodeId}/{runtime.LastNodeSequenceId}",
                order, observedAtUtc,
                expected: $">= {runtime.LastNodeSequenceId}",
                actual: anchor.SequenceId.ToString()));
        }

        if (!NodeContentEquals(anchorInCurrent, anchor))
        {
            findings.Add(CreateFinding("VDA-ORD-UPDATE-ANCHOR-CHANGED", "ERROR",
                $"Nội dung stitching node {anchor.NodeId}/{anchor.SequenceId} bị thay đổi so với order trước",
                order, observedAtUtc,
                expected: "giữ nguyên nội dung node stitching",
                actual: "nodePosition/actions khác so với order hiện tại"));
        }

        CheckUpdatePrefixAndReleased(_currentOrder, order, anchor.SequenceId, observedAtUtc, findings);

        if (OrderUpdateMerger.TryMerge(_currentOrder, order, out var mergedOrder, out _))
            _currentOrder = mergedOrder;
        else
            _currentOrder = Clone(order);
    }

    private void CheckUpdatePrefixAndReleased(
        Vda5050Order current,
        Vda5050Order incoming,
        int anchorSequenceId,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var currentNodesBySeq = (current.Nodes ?? []).Where(n => n is not null)
            .GroupBy(n => n.SequenceId).ToDictionary(g => g.Key, g => g.First());
        var incomingNodesBySeq = (incoming.Nodes ?? []).Where(n => n is not null)
            .GroupBy(n => n.SequenceId).ToDictionary(g => g.Key, g => g.First());

        foreach (var incomingNode in incomingNodesBySeq.Values)
        {
            if (incomingNode.SequenceId < anchorSequenceId)
            {
                if (!currentNodesBySeq.TryGetValue(incomingNode.SequenceId, out var currentNode) ||
                    !NodeIdsEqual(currentNode.NodeId, incomingNode.NodeId) ||
                    currentNode.Released != incomingNode.Released ||
                    !NodeContentEquals(currentNode, incomingNode))
                {
                    findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-PREFIX", "ERROR",
                        $"Update đổi node prefix {incomingNode.NodeId}/{incomingNode.SequenceId} (trước anchor {anchorSequenceId})",
                        observedAtUtc,
                        expected: "prefix trước anchor giữ nguyên",
                        actual: $"{incomingNode.NodeId}/{incomingNode.SequenceId} released={incomingNode.Released}"));
                }
            }

            if (currentNodesBySeq.TryGetValue(incomingNode.SequenceId, out var previousNode) &&
                previousNode.Released && !incomingNode.Released)
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-RELEASED-REGRESSION", "ERROR",
                    $"Node released {previousNode.NodeId}/{previousNode.SequenceId} bị chuyển thành released=false",
                    observedAtUtc,
                    expected: "released=true (không được thu hồi)",
                    actual: "released=false"));
            }
        }

        // Node/edge đã released trong base (seq >= anchor) không được xóa/đổi.
        foreach (var currentNode in currentNodesBySeq.Values.Where(n => n.Released && n.SequenceId >= anchorSequenceId))
        {
            if (!incomingNodesBySeq.TryGetValue(currentNode.SequenceId, out var incomingNode))
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-RELEASED", "ERROR",
                    $"Update xóa node released {currentNode.NodeId}/{currentNode.SequenceId} khỏi base",
                    observedAtUtc,
                    expected: $"giữ node {currentNode.NodeId}/{currentNode.SequenceId}",
                    actual: "không có trong update"));
            }
            else if (!NodeIdsEqual(currentNode.NodeId, incomingNode.NodeId))
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-RELEASED", "ERROR",
                    $"Update đổi node released {currentNode.NodeId}/{currentNode.SequenceId} thành {incomingNode.NodeId}",
                    observedAtUtc,
                    expected: currentNode.NodeId, actual: incomingNode.NodeId));
            }
            else if (!incomingNode.Released)
            {
                // Đã có finding VDA-ORD-RELEASED-REGRESSION ở trên; bỏ qua để không trùng.
            }
            else if (!NodeContentEquals(currentNode, incomingNode))
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-RELEASED-CHANGED", "ERROR",
                    $"Nội dung node released {currentNode.NodeId}/{currentNode.SequenceId} bị thay đổi trong update",
                    observedAtUtc,
                    expected: "node released giữ nguyên nodePosition/actions",
                    actual: "nodePosition/actions khác"));
            }
        }

        var currentEdgesBySeq = (current.Edges ?? []).Where(e => e is not null)
            .GroupBy(e => e.SequenceId).ToDictionary(g => g.Key, g => g.First());
        var incomingEdgesBySeq = (incoming.Edges ?? []).Where(e => e is not null)
            .GroupBy(e => e.SequenceId).ToDictionary(g => g.Key, g => g.First());

        foreach (var incomingEdge in incomingEdgesBySeq.Values)
        {
            if (currentEdgesBySeq.TryGetValue(incomingEdge.SequenceId, out var previousEdge) &&
                previousEdge.Released && !incomingEdge.Released)
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-RELEASED-REGRESSION", "ERROR",
                    $"Edge released {previousEdge.EdgeId}/{previousEdge.SequenceId} bị chuyển thành released=false",
                    observedAtUtc,
                    expected: "released=true (không được thu hồi)",
                    actual: "released=false"));
            }
        }

        foreach (var currentEdge in currentEdgesBySeq.Values.Where(e => e.Released && e.SequenceId >= anchorSequenceId))
        {
            if (!incomingEdgesBySeq.TryGetValue(currentEdge.SequenceId, out var incomingEdge) ||
                !string.Equals(currentEdge.EdgeId?.Trim(), incomingEdge.EdgeId?.Trim(), StringComparison.Ordinal) ||
                !string.Equals(currentEdge.StartNodeId?.Trim(), incomingEdge.StartNodeId?.Trim(), StringComparison.Ordinal) ||
                !string.Equals(currentEdge.EndNodeId?.Trim(), incomingEdge.EndNodeId?.Trim(), StringComparison.Ordinal))
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-RELEASED", "ERROR",
                    $"Update xóa/đổi edge released {currentEdge.EdgeId}/{currentEdge.SequenceId}",
                    observedAtUtc,
                    expected: $"giữ edge {currentEdge.EdgeId} ({currentEdge.StartNodeId}->{currentEdge.EndNodeId})",
                    actual: incomingEdgesBySeq.TryGetValue(currentEdge.SequenceId, out var replacement)
                        ? $"{replacement.EdgeId} ({replacement.StartNodeId}->{replacement.EndNodeId})"
                        : "không có trong update"));
            }
            else if (incomingEdge.Released && !EdgeContentEquals(currentEdge, incomingEdge))
            {
                findings.Add(FindingForOrder(incoming, "VDA-ORD-UPDATE-RELEASED-CHANGED", "ERROR",
                    $"Nội dung edge released {currentEdge.EdgeId}/{currentEdge.SequenceId} bị thay đổi trong update",
                    observedAtUtc,
                    expected: "edge released giữ nguyên actions/maxSpeed/trajectory/...",
                    actual: "nội dung edge khác"));
            }
        }
    }

    private static bool NodeContentEquals(Node left, Node right)
    {
        if (!string.Equals(left.NodeId?.Trim(), right.NodeId?.Trim(), StringComparison.Ordinal)) return false;
        var lp = left.NodePosition;
        var rp = right.NodePosition;
        if (lp is null != rp is null) return false;
        if (lp is not null && rp is not null &&
            (lp.X != rp.X || lp.Y != rp.Y || lp.Theta != rp.Theta ||
             !string.Equals(lp.MapId?.Trim(), rp.MapId?.Trim(), StringComparison.Ordinal)))
            return false;
        return ActionsEqual(left.Actions, right.Actions);
    }

    private static bool EdgeContentEquals(Edge left, Edge right)
    {
        return string.Equals(left.EdgeId?.Trim(), right.EdgeId?.Trim(), StringComparison.Ordinal) &&
               string.Equals(left.StartNodeId?.Trim(), right.StartNodeId?.Trim(), StringComparison.Ordinal) &&
               string.Equals(left.EndNodeId?.Trim(), right.EndNodeId?.Trim(), StringComparison.Ordinal) &&
               left.MaxSpeed == right.MaxSpeed &&
               left.Orientation == right.Orientation &&
               string.Equals(left.OrientationType, right.OrientationType, StringComparison.Ordinal) &&
               string.Equals(left.Direction, right.Direction, StringComparison.Ordinal) &&
               left.RotationAllowed == right.RotationAllowed &&
               left.MaxRotationSpeed == right.MaxRotationSpeed &&
               left.Length == right.Length &&
               JsonSerializer.Serialize(left.Trajectory) == JsonSerializer.Serialize(right.Trajectory) &&
               ActionsEqual(left.Actions, right.Actions);
    }

    private static bool ActionsEqual(List<VdaAction>? left, List<VdaAction>? right)
        => JsonSerializer.Serialize(left ?? []) == JsonSerializer.Serialize(right ?? []);

    private void CheckTopicIdentity(
        string topic,
        string expectedTopicType,
        string? payloadManufacturer,
        string? payloadSerialNumber,
        Vda5050Order? order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings,
        string ruleId)
    {
        var segments = topic.Split('/', StringSplitOptions.RemoveEmptyEntries);
        if (segments.Length >= 5)
        {
            var topicManufacturer = segments[2];
            var topicSerial = segments[3];
            var topicType = segments[4];
            if (!string.Equals(topicType, expectedTopicType, StringComparison.Ordinal))
                findings.Add(FindingForOrder(order, ruleId, "ERROR",
                    $"Topic '{topic}' không phải loại '{expectedTopicType}'",
                    observedAtUtc, expected: expectedTopicType, actual: topicType));
            if (!string.Equals(topicManufacturer, payloadManufacturer?.Trim(), StringComparison.Ordinal))
                findings.Add(FindingForOrder(order, ruleId, "ERROR",
                    $"manufacturer payload '{payloadManufacturer}' khác topic '{topicManufacturer}'",
                    observedAtUtc, expected: topicManufacturer, actual: payloadManufacturer));
            if (!string.Equals(topicSerial, payloadSerialNumber?.Trim(), StringComparison.Ordinal))
                findings.Add(FindingForOrder(order, ruleId, "ERROR",
                    $"serialNumber payload '{payloadSerialNumber}' khác topic '{topicSerial}'",
                    observedAtUtc, expected: topicSerial, actual: payloadSerialNumber));
        }

        if (!string.IsNullOrWhiteSpace(payloadSerialNumber) &&
            !string.Equals(payloadSerialNumber.Trim(), _serialNumber, StringComparison.Ordinal) &&
            segments.Length < 5)
        {
            findings.Add(FindingForOrder(order, ruleId, "ERROR",
                $"serialNumber payload '{payloadSerialNumber}' không khớp AGV '{_serialNumber}'",
                observedAtUtc, expected: _serialNumber, actual: payloadSerialNumber));
        }

        if (!string.IsNullOrWhiteSpace(payloadManufacturer) &&
            !string.IsNullOrWhiteSpace(_manufacturer) &&
            !string.Equals(payloadManufacturer.Trim(), _manufacturer, StringComparison.Ordinal))
        {
            findings.Add(FindingForOrder(order, ruleId, "WARNING",
                $"manufacturer payload '{payloadManufacturer}' khác cấu hình AGV '{_manufacturer}'",
                observedAtUtc, expected: _manufacturer, actual: payloadManufacturer));
        }
    }

    private bool CheckHeaderId(
        ref long? lastHeaderId,
        long headerId,
        string? orderId,
        int orderUpdateId,
        Vda5050Order order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings,
        string rulePrefix)
    {
        var duplicate = false;
        if (lastHeaderId.HasValue)
        {
            var last = lastHeaderId.Value;
            if (headerId == last)
            {
                var sameContent = string.Equals(_lastOrderHeaderOrderId, orderId, StringComparison.Ordinal) &&
                                  _lastOrderHeaderUpdateId == orderUpdateId;
                if (sameContent)
                {
                    findings.Add(FindingForOrder(order, rulePrefix + "-DUP", "WARNING",
                        $"headerId={headerId} bị lặp với cùng orderId/updateId (QoS redelivery?)",
                        observedAtUtc, expected: "headerId tăng dần", actual: headerId.ToString()));
                    duplicate = true;
                }
                else
                {
                    findings.Add(FindingForOrder(order, rulePrefix + "-DUP", "ERROR",
                        $"headerId={headerId} bị lặp nhưng nội dung order khác",
                        observedAtUtc, expected: "headerId duy nhất & tăng dần", actual: headerId.ToString()));
                }
            }
            else if (headerId < last)
            {
                findings.Add(FindingForOrder(order, rulePrefix + "-ORDER", "ERROR",
                    $"headerId giảm từ {last} xuống {headerId}",
                    observedAtUtc, expected: $"> {last}", actual: headerId.ToString()));
            }
            else if (headerId > last + 1)
            {
                findings.Add(FindingForOrder(order, rulePrefix + "-GAP", "WARNING",
                    $"headerId nhảy cóc từ {last} lên {headerId} (spec: tăng 1 mỗi message)",
                    observedAtUtc, expected: (last + 1).ToString(), actual: headerId.ToString()));
            }
        }

        lastHeaderId = headerId;
        return duplicate;
    }

    private bool CheckInstantHeaderId(
        ref long? lastHeaderId,
        long headerId,
        Vda5050InstantActions instantActions,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var duplicate = false;
        if (lastHeaderId.HasValue)
        {
            var last = lastHeaderId.Value;
            if (headerId == last)
            {
                findings.Add(CreateFinding("VDA-IA-HEADER-DUP", "WARNING",
                    $"headerId={headerId} bị lặp trên topic instantActions (QoS redelivery?)",
                    null, observedAtUtc, expected: "headerId tăng dần", actual: headerId.ToString()));
                duplicate = true;
            }
            else if (headerId < last)
            {
                findings.Add(CreateFinding("VDA-IA-HEADER-ORDER", "ERROR",
                    $"headerId giảm từ {last} xuống {headerId} trên topic instantActions",
                    null, observedAtUtc, expected: $"> {last}", actual: headerId.ToString()));
            }
            else if (headerId > last + 1)
            {
                findings.Add(CreateFinding("VDA-IA-HEADER-GAP", "WARNING",
                    $"headerId nhảy cóc từ {last} lên {headerId} trên topic instantActions",
                    null, observedAtUtc, expected: (last + 1).ToString(), actual: headerId.ToString()));
            }
        }

        lastHeaderId = headerId;
        return duplicate;
    }

    private HashSet<string>? CollectActiveOrderActionIds()
    {
        if (_currentOrder is null) return null;
        var ids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in _currentOrder.Nodes ?? [])
        foreach (var action in node?.Actions ?? [])
            if (!string.IsNullOrWhiteSpace(action?.ActionId)) ids.Add(action.ActionId.Trim());
        foreach (var edge in _currentOrder.Edges ?? [])
        foreach (var action in edge?.Actions ?? [])
            if (!string.IsNullOrWhiteSpace(action?.ActionId)) ids.Add(action.ActionId.Trim());
        return ids;
    }

    private static Vda5050Order Clone(Vda5050Order order) => new()
    {
        HeaderId = order.HeaderId,
        Timestamp = order.Timestamp,
        Version = order.Version,
        Manufacturer = order.Manufacturer,
        SerialNumber = order.SerialNumber,
        OrderId = order.OrderId,
        OrderUpdateId = order.OrderUpdateId,
        ZoneSetId = order.ZoneSetId,
        Nodes = (order.Nodes ?? []).Where(n => n is not null).OrderBy(n => n.SequenceId).ToList(),
        Edges = (order.Edges ?? []).Where(e => e is not null).OrderBy(e => e.SequenceId).ToList()
    };

    private static bool NodeIdsEqual(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left) &&
           !string.IsNullOrWhiteSpace(right) &&
           string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);

    private static ConformanceFinding FindingForOrder(
        Vda5050Order? order,
        string ruleId,
        string severity,
        string message,
        DateTime observedAtUtc,
        string? expected = null,
        string? actual = null)
        => CreateFinding(ruleId, severity, message, order, observedAtUtc, expected, actual);

    private static ConformanceFinding CreateFinding(
        string ruleId,
        string severity,
        string message,
        Vda5050Order? order,
        DateTime observedAtUtc,
        string? expected = null,
        string? actual = null) => new()
    {
        RuleId = ruleId,
        Severity = severity,
        Message = message,
        OrderId = order?.OrderId,
        OrderUpdateId = order?.OrderUpdateId,
        Expected = expected,
        Actual = actual,
        ObservedAtUtc = observedAtUtc == default ? DateTime.UtcNow : observedAtUtc
    };
}
