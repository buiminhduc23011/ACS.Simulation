using System.Text.RegularExpressions;
using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>
/// Kiểm tra tĩnh một message order / instantActions theo VDA5050 (profile 2.0).
/// Thuần, không I/O, không giữ state — phần lifecycle (orderUpdateId, anchor, released qua nhiều message)
/// nằm ở <see cref="OrderConformanceTracker"/>.
/// </summary>
public static class Vda5050ConformanceChecks
{
    public const string ExpectedVersionPrefix = "2.0";
    public const double MaxClockSkewMinutes = 10;

    // VDA5050: IDs nên chỉ dùng A-Z a-z 0-9 _ - . :
    private static readonly Regex IdPattern = new("^[A-Za-z0-9_.:-]+$", RegexOptions.Compiled);
    private const double Pi = Math.PI;

    private static readonly HashSet<string> ValidBlockingTypes =
        new(StringComparer.OrdinalIgnoreCase) { "NONE", "SOFT", "HARD" };

    private static readonly HashSet<string> ValidOrientationTypes =
        new(StringComparer.OrdinalIgnoreCase) { "GLOBAL", "TANGENTIAL" };

    public static List<ConformanceFinding> ValidateOrder(
        Vda5050Order? order,
        DateTime observedAtUtc,
        string expectedVersionPrefix = ExpectedVersionPrefix)
    {
        var findings = new List<ConformanceFinding>();
        if (order is null)
        {
            Add(findings, "VDA-ORD-NULL", "ERROR", "Order payload rỗng/null", null, observedAtUtc);
            return findings;
        }

        if (string.IsNullOrWhiteSpace(order.OrderId))
            Add(findings, "VDA-ORD-ID-EMPTY", "ERROR", "orderId rỗng", order, observedAtUtc);
        else
            ValidateIdFormat(order.OrderId, "orderId", "VDA-ORD-ID-FORMAT", order, observedAtUtc, findings);

        if (order.OrderUpdateId < 0)
            Add(findings, "VDA-ORD-UPDATEID-NEGATIVE", "ERROR",
                "orderUpdateId âm", order, observedAtUtc,
                expected: ">= 0", actual: order.OrderUpdateId.ToString());

        if (order.HeaderId < 0)
            Add(findings, "VDA-ORD-HEADER-NEGATIVE", "ERROR",
                "headerId âm", order, observedAtUtc, expected: "uint32 >= 0", actual: order.HeaderId.ToString());
        else if (order.HeaderId > uint.MaxValue)
            Add(findings, "VDA-ORD-HEADER-RANGE", "ERROR",
                "headerId vượt quá uint32", order, observedAtUtc,
                expected: $"<= {uint.MaxValue}", actual: order.HeaderId.ToString());

        if (!string.IsNullOrWhiteSpace(order.ZoneSetId))
            ValidateIdFormat(order.ZoneSetId, "zoneSetId", "VDA-ORD-ID-FORMAT", order, observedAtUtc, findings);

        ValidateVersion(order.Version, order, observedAtUtc, findings, "VDA-ORD-VERSION");
        ValidateTimestamp(order.Timestamp, order, observedAtUtc, findings, "VDA-ORD-TIMESTAMP");

        if (order.Nodes is null)
            Add(findings, "VDA-ORD-NODES-NULL", "ERROR", "nodes bị null", order, observedAtUtc);
        if (order.Edges is null)
            Add(findings, "VDA-ORD-EDGES-NULL", "ERROR", "edges bị null", order, observedAtUtc);

        var nodes = (order.Nodes ?? []).Where(n => n is not null).ToList();
        var edges = (order.Edges ?? []).Where(e => e is not null).ToList();
        if (order.Nodes is not null && order.Nodes.Count == 0)
            Add(findings, "VDA-ORD-EMPTY", "ERROR", "Order không có node nào", order, observedAtUtc);

        // Update được phép bắt đầu từ anchor (sequenceId > 0), order mới phải bắt đầu từ node 0.
        var isUpdatePayload = order.OrderUpdateId > 0;

        ValidateArrayOrder(order, order.Nodes, order.Edges, observedAtUtc, findings);
        ValidateNodeAndEdgeSequences(order, nodes, edges, isUpdatePayload, observedAtUtc, findings);
        ValidateReleases(order, nodes, edges, observedAtUtc, findings);
        ValidateNodePositions(order, nodes, observedAtUtc, findings);
        ValidateActions(order, nodes, edges, observedAtUtc, findings);

        return findings;
    }

    public static List<ConformanceFinding> ValidateInstantActions(
        Vda5050InstantActions? instantActions,
        DateTime observedAtUtc,
        string expectedVersionPrefix = ExpectedVersionPrefix,
        IReadOnlySet<string>? activeOrderActionIds = null)
    {
        var findings = new List<ConformanceFinding>();
        if (instantActions is null)
        {
            Add(findings, "VDA-IA-NULL", "ERROR", "instantActions payload rỗng/null", null, observedAtUtc);
            return findings;
        }

        if (instantActions.HeaderId < 0)
            Add(findings, "VDA-IA-HEADER-NEGATIVE", "ERROR",
                "headerId âm trên instantActions", null, observedAtUtc,
                expected: "uint32 >= 0", actual: instantActions.HeaderId.ToString());
        else if (instantActions.HeaderId > uint.MaxValue)
            Add(findings, "VDA-IA-HEADER-RANGE", "ERROR",
                "headerId vượt quá uint32 trên instantActions", null, observedAtUtc,
                expected: $"<= {uint.MaxValue}", actual: instantActions.HeaderId.ToString());

        ValidateVersion(instantActions.Version, null, observedAtUtc, findings, "VDA-IA-VERSION");
        ValidateTimestamp(instantActions.Timestamp, null, observedAtUtc, findings, "VDA-IA-TIMESTAMP");

        if (instantActions.Actions is null || instantActions.Actions.Count == 0)
        {
            Add(findings, "VDA-IA-EMPTY", "ERROR", "instantActions không có action nào", null, observedAtUtc);
            return findings;
        }

        var seenActionIds = new HashSet<string>(StringComparer.Ordinal);
        var hasPause = false;
        var hasResume = false;
        foreach (var action in instantActions.Actions)
        {
            if (action is null)
            {
                Add(findings, "VDA-IA-ACTION-NULL", "ERROR", "instantActions chứa action null", null, observedAtUtc);
                continue;
            }

            ValidateAction(action, "instantActions", null, observedAtUtc, findings, seenActionIds,
                duplicateRuleId: "VDA-IA-ACTION-DUP");

            var type = (action.ActionType ?? string.Empty).Trim();
            if (type.Equals("startPause", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("pause", StringComparison.OrdinalIgnoreCase)) hasPause = true;
            if (type.Equals("stopPause", StringComparison.OrdinalIgnoreCase) ||
                type.Equals("resume", StringComparison.OrdinalIgnoreCase)) hasResume = true;

            if (activeOrderActionIds is not null &&
                !string.IsNullOrWhiteSpace(action.ActionId) &&
                activeOrderActionIds.Contains(action.ActionId.Trim()))
            {
                Add(findings, "VDA-IA-ACTION-ACTIVE-DUP", "WARNING",
                    $"actionId '{action.ActionId}' trùng action đang có trong order hiện tại",
                    null, observedAtUtc, expected: "actionId mới", actual: action.ActionId);
            }
        }

        if (hasPause && hasResume)
        {
            Add(findings, "VDA-IA-PAUSE-CONFLICT", "WARNING",
                "Cùng một instantActions chứa cả pause và resume",
                null, observedAtUtc);
        }

        return findings;
    }

    private static void ValidateArrayOrder(
        Vda5050Order order,
        List<Node>? rawNodes,
        List<Edge>? rawEdges,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var nodes = (rawNodes ?? []).Where(n => n is not null).ToList();
        for (var i = 1; i < nodes.Count; i++)
        {
            if (nodes[i].SequenceId < nodes[i - 1].SequenceId)
            {
                Add(findings, "VDA-ORD-ARRAY-ORDER", "WARNING",
                    "Mảng nodes không theo thứ tự sequenceId tăng dần",
                    order, observedAtUtc,
                    expected: "nodes sắp xếp tăng dần",
                    actual: $"node seq {nodes[i].SequenceId} đứng sau {nodes[i - 1].SequenceId}");
                break;
            }
        }

        var edges = (rawEdges ?? []).Where(e => e is not null).ToList();
        for (var i = 1; i < edges.Count; i++)
        {
            if (edges[i].SequenceId < edges[i - 1].SequenceId)
            {
                Add(findings, "VDA-ORD-ARRAY-ORDER", "WARNING",
                    "Mảng edges không theo thứ tự sequenceId tăng dần",
                    order, observedAtUtc,
                    expected: "edges sắp xếp tăng dần",
                    actual: $"edge seq {edges[i].SequenceId} đứng sau {edges[i - 1].SequenceId}");
                break;
            }
        }
    }

    private static void ValidateNodeAndEdgeSequences(
        Vda5050Order order,
        List<Node> nodes,
        List<Edge> edges,
        bool isUpdatePayload,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var nodeSeqSeen = new HashSet<int>();
        foreach (var node in nodes)
        {
            if (string.IsNullOrWhiteSpace(node.NodeId))
                Add(findings, "VDA-ORD-NODE-ID-EMPTY", "ERROR", "nodeId rỗng", order, observedAtUtc);
            else
                ValidateIdFormat(node.NodeId, $"nodeId '{node.NodeId}'", "VDA-ORD-ID-FORMAT",
                    order, observedAtUtc, findings);

            if (node.SequenceId < 0)
                Add(findings, "VDA-ORD-EG-SEQ", "ERROR",
                    $"node {node.NodeId} có sequenceId âm", order, observedAtUtc,
                    expected: ">= 0", actual: node.SequenceId.ToString());
            else if (node.SequenceId % 2 != 0)
                Add(findings, "VDA-ORD-SEQ-PARITY", "ERROR",
                    $"node {node.NodeId} sequenceId={node.SequenceId} phải là số chẵn", order, observedAtUtc,
                    expected: "node sequenceId chẵn", actual: node.SequenceId.ToString());
            if (!nodeSeqSeen.Add(node.SequenceId))
                Add(findings, "VDA-ORD-SEQ-DUP", "ERROR",
                    $"node sequenceId={node.SequenceId} bị lặp", order, observedAtUtc,
                    expected: "sequenceId duy nhất", actual: node.SequenceId.ToString());
        }

        var edgeSeqSeen = new HashSet<int>();
        foreach (var edge in edges)
        {
            if (string.IsNullOrWhiteSpace(edge.EdgeId))
                Add(findings, "VDA-ORD-EDGE-ID-EMPTY", "ERROR", "edgeId rỗng", order, observedAtUtc);
            else
                ValidateIdFormat(edge.EdgeId, $"edgeId '{edge.EdgeId}'", "VDA-ORD-ID-FORMAT",
                    order, observedAtUtc, findings);

            if (edge.SequenceId < 0)
                Add(findings, "VDA-ORD-EG-SEQ", "ERROR",
                    $"edge {edge.EdgeId} có sequenceId âm", order, observedAtUtc,
                    expected: ">= 0", actual: edge.SequenceId.ToString());
            else if (edge.SequenceId % 2 != 1)
                Add(findings, "VDA-ORD-SEQ-PARITY", "ERROR",
                    $"edge {edge.EdgeId} sequenceId={edge.SequenceId} phải là số lẻ", order, observedAtUtc,
                    expected: "edge sequenceId lẻ", actual: edge.SequenceId.ToString());
            if (!edgeSeqSeen.Add(edge.SequenceId))
                Add(findings, "VDA-ORD-SEQ-DUP", "ERROR",
                    $"edge sequenceId={edge.SequenceId} bị lặp", order, observedAtUtc,
                    expected: "sequenceId duy nhất", actual: edge.SequenceId.ToString());

            if (edge.OrientationType is not null && !ValidOrientationTypes.Contains(edge.OrientationType.Trim()))
                Add(findings, "VDA-ORD-ORIENTATION-TYPE", "ERROR",
                    $"edge {edge.EdgeId} orientationType='{edge.OrientationType}' không thuộc GLOBAL|TANGENTIAL",
                    order, observedAtUtc, expected: "GLOBAL|TANGENTIAL", actual: edge.OrientationType);
            if (edge.MaxSpeed is <= 0 || (edge.MaxSpeed.HasValue && !double.IsFinite(edge.MaxSpeed.Value)))
                Add(findings, "VDA-ORD-MAXSPEED", "WARNING",
                    $"edge {edge.EdgeId} maxSpeed={edge.MaxSpeed} không dương",
                    order, observedAtUtc, expected: "> 0", actual: edge.MaxSpeed?.ToString());
            if (edge.MaxRotationSpeed is <= 0 || (edge.MaxRotationSpeed.HasValue && !double.IsFinite(edge.MaxRotationSpeed.Value)))
                Add(findings, "VDA-ORD-MAXROTSPEED", "WARNING",
                    $"edge {edge.EdgeId} maxRotationSpeed={edge.MaxRotationSpeed} không dương",
                    order, observedAtUtc, expected: "> 0", actual: edge.MaxRotationSpeed?.ToString());
            if (edge.Length is <= 0 || (edge.Length.HasValue && !double.IsFinite(edge.Length.Value)))
                Add(findings, "VDA-ORD-EDGE-LENGTH", "WARNING",
                    $"edge {edge.EdgeId} length={edge.Length} không dương",
                    order, observedAtUtc, expected: "> 0", actual: edge.Length?.ToString());
            if (edge.Orientation.HasValue &&
                (!double.IsFinite(edge.Orientation.Value) ||
                 edge.Orientation.Value < -Pi - 1e-6 || edge.Orientation.Value > Pi + 1e-6))
                Add(findings, "VDA-ORD-EDGE-ORIENTATION", "WARNING",
                    $"edge {edge.EdgeId} orientation={edge.Orientation} ngoài [-π, π]",
                    order, observedAtUtc, expected: "[-π, π]", actual: edge.Orientation?.ToString());

            ValidateTrajectory(order, edge, observedAtUtc, findings);
        }

        // Trộn node/edge theo sequenceId để kiểm tra xen kẽ, liên tục và edge nối đúng node.
        var entityKinds = new SortedDictionary<int, (bool IsNode, string Id)>();
        foreach (var node in nodes)
        {
            if (!entityKinds.TryAdd(node.SequenceId, (true, node.NodeId ?? string.Empty)))
                Add(findings, "VDA-ORD-SEQ-DUP", "ERROR",
                    $"sequenceId={node.SequenceId} được dùng cho cả node và edge", order, observedAtUtc);
        }
        foreach (var edge in edges)
        {
            if (!entityKinds.TryAdd(edge.SequenceId, (false, edge.EdgeId ?? string.Empty)))
                Add(findings, "VDA-ORD-SEQ-DUP", "ERROR",
                    $"sequenceId={edge.SequenceId} được dùng cho cả node và edge", order, observedAtUtc);
        }
        if (entityKinds.Count == 0) return;

        var ordered = entityKinds.ToList();
        var firstSeq = ordered[0].Key;
        var firstIsNode = ordered[0].Value.IsNode;
        if (!firstIsNode)
            Add(findings, "VDA-ORD-SEQ-START", "ERROR",
                $"Order phải bắt đầu bằng node, nhưng sequenceId={firstSeq} là edge",
                order, observedAtUtc, expected: "node đầu tiên", actual: $"edge seq={firstSeq}");
        else if (!isUpdatePayload && firstSeq != 0)
            Add(findings, "VDA-ORD-SEQ-START", "ERROR",
                $"Order mới phải bắt đầu bằng node sequenceId=0, đang là {firstSeq}",
                order, observedAtUtc, expected: "0", actual: firstSeq.ToString());

        for (var i = 1; i < ordered.Count; i++)
        {
            var expectedSeq = ordered[i - 1].Key + 1;
            var actualSeq = ordered[i].Key;
            if (actualSeq != expectedSeq)
            {
                Add(findings, "VDA-ORD-SEQ-GAP", "ERROR",
                    $"Thiếu sequenceId={expectedSeq} giữa {ordered[i - 1].Key} và {actualSeq}",
                    order, observedAtUtc, expected: expectedSeq.ToString(), actual: actualSeq.ToString());
                break;
            }
        }

        if (!ordered[^1].Value.IsNode)
            Add(findings, "VDA-ORD-ENDS-EDGE", "WARNING",
                $"Order kết thúc bằng edge seq={ordered[^1].Key} (thiếu node cuối)",
                order, observedAtUtc, expected: "node cuối", actual: $"edge seq={ordered[^1].Key}");

        // Edge chain: edge giữa hai node phải nối đúng startNodeId/endNodeId.
        var orderedNodes = nodes.OrderBy(n => n.SequenceId).ToList();
        foreach (var edge in edges.OrderBy(e => e.SequenceId))
        {
            var prevNode = orderedNodes.LastOrDefault(n => n.SequenceId < edge.SequenceId);
            var nextNode = orderedNodes.FirstOrDefault(n => n.SequenceId > edge.SequenceId);
            if (prevNode is not null &&
                !string.Equals(edge.StartNodeId?.Trim(), prevNode.NodeId?.Trim(), StringComparison.Ordinal))
            {
                Add(findings, "VDA-ORD-EDGE-CHAIN", "ERROR",
                    $"edge {edge.EdgeId} (seq {edge.SequenceId}) startNodeId='{edge.StartNodeId}' không nối từ node {prevNode.NodeId}/{prevNode.SequenceId}",
                    order, observedAtUtc, expected: prevNode.NodeId, actual: edge.StartNodeId);
            }
            if (nextNode is not null &&
                !string.Equals(edge.EndNodeId?.Trim(), nextNode.NodeId?.Trim(), StringComparison.Ordinal))
            {
                Add(findings, "VDA-ORD-EDGE-CHAIN", "ERROR",
                    $"edge {edge.EdgeId} (seq {edge.SequenceId}) endNodeId='{edge.EndNodeId}' không nối tới node {nextNode.NodeId}/{nextNode.SequenceId}",
                    order, observedAtUtc, expected: nextNode.NodeId, actual: edge.EndNodeId);
            }
            if (string.IsNullOrWhiteSpace(edge.StartNodeId) || string.IsNullOrWhiteSpace(edge.EndNodeId))
                Add(findings, "VDA-ORD-EDGE-CHAIN", "ERROR",
                    $"edge {edge.EdgeId} thiếu startNodeId/endNodeId", order, observedAtUtc,
                    expected: "startNodeId & endNodeId", actual: $"start='{edge.StartNodeId}', end='{edge.EndNodeId}'");
            // Edge phải nối hai node liền kề đang tồn tại trong order.
            if (prevNode is null || nextNode is null)
                Add(findings, "VDA-ORD-EDGE-CHAIN", "ERROR",
                    $"edge {edge.EdgeId} không nằm giữa hai node liền kề trong order",
                    order, observedAtUtc,
                    expected: "edge giữa 2 node", actual: $"edge seq={edge.SequenceId} thiếu node trước/sau");
        }
    }

    private static void ValidateTrajectory(
        Vda5050Order order,
        Edge edge,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var trajectory = edge.Trajectory;
        if (trajectory is null) return;
        var where = $"edge {edge.EdgeId} trajectory";

        if (trajectory.Degree < 1)
            Add(findings, "VDA-ORD-TRAJECTORY-DEGREE", "ERROR",
                $"{where}: degree={trajectory.Degree} phải >= 1",
                order, observedAtUtc, expected: ">= 1", actual: trajectory.Degree.ToString());

        var controlPoints = trajectory.ControlPoints ?? [];
        var knots = trajectory.KnotVector ?? [];
        if (controlPoints.Count == 0)
            Add(findings, "VDA-ORD-TRAJECTORY-CONTROL", "ERROR",
                $"{where}: controlPoints rỗng", order, observedAtUtc);
        if (knots.Count == 0)
            Add(findings, "VDA-ORD-TRAJECTORY-KNOTS", "ERROR",
                $"{where}: knotVector rỗng", order, observedAtUtc);

        if (trajectory.Degree >= 1 && controlPoints.Count > 0 && knots.Count > 0)
        {
            var expectedKnotCount = controlPoints.Count + trajectory.Degree + 1;
            if (knots.Count != expectedKnotCount)
                Add(findings, "VDA-ORD-TRAJECTORY-KNOT-COUNT", "ERROR",
                    $"{where}: knotVector có {knots.Count} phần tử, phải là n + degree + 1 = {expectedKnotCount}",
                    order, observedAtUtc, expected: expectedKnotCount.ToString(), actual: knots.Count.ToString());
        }

        for (var i = 1; i < knots.Count; i++)
        {
            if (!double.IsFinite(knots[i]) || !double.IsFinite(knots[i - 1]) || knots[i] < knots[i - 1])
            {
                Add(findings, "VDA-ORD-TRAJECTORY-KNOT-ORDER", "ERROR",
                    $"{where}: knotVector không tăng (knot[{i}]={knots[i]} < knot[{i - 1}]={knots[i - 1]})",
                    order, observedAtUtc, expected: "knot không giảm", actual: $"{knots[i - 1]} -> {knots[i]}");
                break;
            }
        }

        for (var i = 0; i < controlPoints.Count; i++)
        {
            var point = controlPoints[i];
            if (point is null || !double.IsFinite(point.X) || !double.IsFinite(point.Y))
                Add(findings, "VDA-ORD-TRAJECTORY-CONTROL", "ERROR",
                    $"{where}: controlPoint[{i}] có x/y không hợp lệ",
                    order, observedAtUtc);
            else if (!double.IsFinite(point.Weight) || point.Weight <= 0)
                Add(findings, "VDA-ORD-TRAJECTORY-WEIGHT", "ERROR",
                    $"{where}: controlPoint[{i}] weight={point.Weight} phải > 0",
                    order, observedAtUtc, expected: "> 0", actual: point.Weight.ToString());
        }
    }

    private static void ValidateReleases(
        Vda5050Order order,
        List<Node> nodes,
        List<Edge> edges,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        // Base phải là prefix liên tục: không được có node/edge released=true nằm sau phần unreleased.
        var seenUnreleasedNode = false;
        foreach (var node in nodes.OrderBy(n => n.SequenceId))
        {
            if (!node.Released) seenUnreleasedNode = true;
            else if (seenUnreleasedNode)
                Add(findings, "VDA-ORD-RELEASED-ORDER", "ERROR",
                    $"node {node.NodeId}/{node.SequenceId} có released=true nhưng nằm sau node released=false",
                    order, observedAtUtc, expected: "released nodes là prefix liên tục",
                    actual: $"node {node.NodeId}/{node.SequenceId} released=true sau horizon");
        }

        var seenUnreleasedEdge = false;
        foreach (var edge in edges.OrderBy(e => e.SequenceId))
        {
            if (!edge.Released) seenUnreleasedEdge = true;
            else if (seenUnreleasedEdge)
                Add(findings, "VDA-ORD-RELEASED-ORDER", "ERROR",
                    $"edge {edge.EdgeId}/{edge.SequenceId} có released=true nhưng nằm sau edge released=false",
                    order, observedAtUtc, expected: "released edges là prefix liên tục",
                    actual: $"edge {edge.EdgeId}/{edge.SequenceId} released=true sau horizon");
        }
    }

    private static void ValidateNodePositions(
        Vda5050Order order,
        List<Node> nodes,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var mapIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        {
            if (node.NodePosition is null)
            {
                if (node.Released)
                    Add(findings, "VDA-ORD-NODE-POS-MISSING", "WARNING",
                        $"node released {node.NodeId}/{node.SequenceId} thiếu nodePosition",
                        order, observedAtUtc);
                continue;
            }

            var pos = node.NodePosition;
            if (!double.IsFinite(pos.X) || !double.IsFinite(pos.Y))
                Add(findings, "VDA-ORD-NODE-POS-INVALID", "ERROR",
                    $"node {node.NodeId}/{node.SequenceId} có x/y không hữu hạn",
                    order, observedAtUtc, expected: "x,y hữu hạn", actual: $"({pos.X}, {pos.Y})");

            if (pos.Theta.HasValue && (!double.IsFinite(pos.Theta.Value) ||
                pos.Theta.Value < -Pi - 1e-6 || pos.Theta.Value > Pi + 1e-6))
                Add(findings, "VDA-ORD-NODE-THETA", "WARNING",
                    $"node {node.NodeId}/{node.SequenceId} theta={pos.Theta} ngoài [-π, π]",
                    order, observedAtUtc, expected: "[-π, π]", actual: pos.Theta?.ToString());

            var mapId = pos.MapId?.Trim();
            if (string.IsNullOrWhiteSpace(mapId))
                Add(findings, "VDA-ORD-MAP-EMPTY", "ERROR",
                    $"node {node.NodeId}/{node.SequenceId} thiếu nodePosition.mapId",
                    order, observedAtUtc);
            else
            {
                mapIds.Add(mapId);
                ValidateIdFormat(mapId, $"mapId '{mapId}'", "VDA-ORD-ID-FORMAT", order, observedAtUtc, findings);
            }
        }

        if (mapIds.Count > 1)
            Add(findings, "VDA-ORD-MAP-MIXED", "WARNING",
                $"Order dùng nhiều mapId: {string.Join(", ", mapIds)}",
                order, observedAtUtc, expected: "một mapId", actual: string.Join(", ", mapIds));
    }

    private static void ValidateActions(
        Vda5050Order order,
        List<Node> nodes,
        List<Edge> edges,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        var seenActionIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var node in nodes)
        foreach (var action in node.Actions ?? [])
            ValidateAction(action, $"node {node.NodeId}/{node.SequenceId}", order, observedAtUtc,
                findings, seenActionIds, duplicateRuleId: "VDA-ORD-ACTION-DUP");

        foreach (var edge in edges)
        foreach (var action in edge.Actions ?? [])
            ValidateAction(action, $"edge {edge.EdgeId}/{edge.SequenceId}", order, observedAtUtc,
                findings, seenActionIds, duplicateRuleId: "VDA-ORD-ACTION-DUP");
    }

    private static void ValidateAction(
        VdaAction? action,
        string location,
        Vda5050Order? order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings,
        HashSet<string> seenActionIds,
        string duplicateRuleId)
    {
        if (action is null)
        {
            Add(findings, "VDA-ORD-ACTION-NULL", "ERROR",
                $"Action null tại {location}", order, observedAtUtc);
            return;
        }

        if (string.IsNullOrWhiteSpace(action.ActionType))
            Add(findings, "VDA-ORD-ACTION-TYPE", "ERROR",
                $"Action thiếu actionType tại {location}", order, observedAtUtc);
        else
            ValidateIdFormat(action.ActionType, $"actionType '{action.ActionType}'", "VDA-ORD-ID-FORMAT",
                order, observedAtUtc, findings);

        if (string.IsNullOrWhiteSpace(action.ActionId))
        {
            Add(findings, "VDA-ORD-ACTION-ID", "ERROR",
                $"Action '{action.ActionType}' tại {location} thiếu actionId", order, observedAtUtc);
        }
        else
        {
            ValidateIdFormat(action.ActionId, $"actionId '{action.ActionId}'", "VDA-ORD-ID-FORMAT",
                order, observedAtUtc, findings);
            if (!seenActionIds.Add(action.ActionId.Trim()))
                Add(findings, duplicateRuleId, "ERROR",
                    $"actionId '{action.ActionId}' bị lặp tại {location}", order, observedAtUtc,
                    expected: "actionId duy nhất", actual: action.ActionId);
        }

        var blocking = action.BlockingType?.Trim() ?? string.Empty;
        if (!ValidBlockingTypes.Contains(blocking))
            Add(findings, "VDA-ORD-ACTION-BLOCKING", "ERROR",
                $"Action '{action.ActionType}' ({action.ActionId}) tại {location} có blockingType='{action.BlockingType}' không hợp lệ",
                order, observedAtUtc, expected: "NONE|SOFT|HARD", actual: action.BlockingType);

        if (action.ActionParameters is null) return;
        var seenKeys = new HashSet<string>(StringComparer.Ordinal);
        foreach (var parameter in action.ActionParameters)
        {
            if (parameter is null)
            {
                Add(findings, "VDA-ORD-ACTION-PARAM", "ERROR",
                    $"Action '{action.ActionId}' tại {location} có parameter null", order, observedAtUtc);
                continue;
            }

            var key = parameter.Key?.Trim() ?? string.Empty;
            if (key.Length == 0)
                Add(findings, "VDA-ORD-ACTION-PARAM-KEY", "ERROR",
                    $"Action '{action.ActionId}' tại {location} có tham số thiếu key", order, observedAtUtc);
            else if (!seenKeys.Add(key))
                Add(findings, "VDA-ORD-ACTION-PARAM-DUP", "ERROR",
                    $"Action '{action.ActionId}' tại {location} có key tham số '{key}' bị lặp",
                    order, observedAtUtc, expected: "key duy nhất", actual: key);
        }
    }

    private static void ValidateIdFormat(
        string? value,
        string what,
        string ruleId,
        Vda5050Order? order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings)
    {
        if (string.IsNullOrEmpty(value)) return;
        if (!IdPattern.IsMatch(value))
            Add(findings, ruleId, "WARNING",
                $"{what} chứa ký tự ngoài tập khuyến nghị A-Z a-z 0-9 _ - . :",
                order, observedAtUtc, expected: "[A-Za-z0-9_.:-]+", actual: value);
    }

    private static void ValidateVersion(
        string? version,
        Vda5050Order? order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings,
        string ruleId)
    {
        if (string.IsNullOrWhiteSpace(version) ||
            !version.Trim().StartsWith(ExpectedVersionPrefix, StringComparison.Ordinal))
        {
            Add(findings, ruleId, "WARNING",
                $"version='{version}' không phải {ExpectedVersionPrefix}.x (ACS đang gửi VDA5050 {ExpectedVersionPrefix})",
                order, observedAtUtc, expected: $"{ExpectedVersionPrefix}.x", actual: version);
        }
    }

    private static void ValidateTimestamp(
        string? timestamp,
        Vda5050Order? order,
        DateTime observedAtUtc,
        List<ConformanceFinding> findings,
        string ruleId)
    {
        if (string.IsNullOrWhiteSpace(timestamp) ||
            !DateTimeOffset.TryParse(timestamp, null, System.Globalization.DateTimeStyles.RoundtripKind, out var parsed))
        {
            Add(findings, ruleId, "WARNING",
                $"timestamp='{timestamp}' không phải ISO-8601 hợp lệ",
                order, observedAtUtc, expected: "ISO-8601", actual: timestamp);
            return;
        }

        var observed = observedAtUtc == default ? DateTime.UtcNow : observedAtUtc;
        var delta = (parsed.UtcDateTime - observed).TotalMinutes;
        if (Math.Abs(delta) > MaxClockSkewMinutes)
            Add(findings, ruleId + "-SKEW", "WARNING",
                $"timestamp lệch {(delta >= 0 ? "+" : "")}{delta:F1} phút so với giờ server",
                order, observedAtUtc,
                expected: $"trong ±{MaxClockSkewMinutes} phút", actual: timestamp);
    }

    private static void Add(
        List<ConformanceFinding> findings,
        string ruleId,
        string severity,
        string message,
        Vda5050Order? order,
        DateTime observedAtUtc,
        string? expected = null,
        string? actual = null)
    {
        findings.Add(new ConformanceFinding
        {
            RuleId = ruleId,
            Severity = severity,
            Message = message,
            OrderId = order?.OrderId,
            OrderUpdateId = order?.OrderUpdateId,
            Expected = expected,
            Actual = actual,
            ObservedAtUtc = observedAtUtc == default ? DateTime.UtcNow : observedAtUtc
        });
    }
}
