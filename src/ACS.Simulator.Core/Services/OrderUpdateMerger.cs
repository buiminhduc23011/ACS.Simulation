using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Gộp order update kiểu tương thích ACS: giữ prefix cũ, thay từ node anchor.</summary>
public static class OrderUpdateMerger
{
    public static bool TryMerge(
        Vda5050Order currentOrder,
        Vda5050Order incomingOrder,
        out Vda5050Order mergedOrder,
        out string rejectReason)
    {
        mergedOrder = null!;
        rejectReason = string.Empty;

        if (incomingOrder.Nodes.Count == 0)
        {
            rejectReason = "it has no nodes";
            return false;
        }

        var incomingNodes = incomingOrder.Nodes.OrderBy(node => node.SequenceId).ToList();
        var firstIncomingNode = incomingNodes[0];
        var matchingAnchor = currentOrder.Nodes.FirstOrDefault(node =>
            node.SequenceId == firstIncomingNode.SequenceId &&
            NodeIdsEqual(node.NodeId, firstIncomingNode.NodeId));

        if (matchingAnchor == null)
        {
            rejectReason = $"it starts at unknown node {firstIncomingNode.NodeId}/{firstIncomingNode.SequenceId}";
            return false;
        }

        var mergedNodes = currentOrder.Nodes
            .Where(node => node.SequenceId < firstIncomingNode.SequenceId)
            .Concat(incomingNodes)
            .OrderBy(node => node.SequenceId)
            .ToList();

        if (mergedNodes.Select(node => node.SequenceId).Distinct().Count() != mergedNodes.Count)
        {
            rejectReason = "node sequences repeat";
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

    public static bool NodeIdsEqual(string? left, string? right)
        => !string.IsNullOrWhiteSpace(left) &&
           !string.IsNullOrWhiteSpace(right) &&
           string.Equals(left.Trim(), right.Trim(), StringComparison.OrdinalIgnoreCase);
}
