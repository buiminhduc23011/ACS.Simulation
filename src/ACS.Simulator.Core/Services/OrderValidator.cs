using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Validate order VDA5050 tối thiểu; giữ tương thích các order ACS thực tế.</summary>
public static class OrderValidator
{
    public static bool TryValidateNewOrder(Vda5050Order? order, out string reason)
    {
        reason = string.Empty;
        if (order == null)
        {
            reason = "order is null";
            return false;
        }

        if (order.Nodes == null)
        {
            reason = "nodes is null";
            return false;
        }

        if (order.Edges == null)
        {
            reason = "edges is null";
            return false;
        }

        if (string.IsNullOrWhiteSpace(order.OrderId))
        {
            reason = "orderId is empty";
            return false;
        }

        if (order.OrderUpdateId < 0)
        {
            reason = "orderUpdateId is negative";
            return false;
        }

        if (order.Nodes.Count == 0)
        {
            reason = "Order has no nodes";
            return false;
        }

        if (!ValidateNodesAndEdges(order.Nodes, order.Edges, out reason))
        {
            return false;
        }

        return true;
    }

    public static bool TryValidateUpdate(
        Vda5050Order currentOrder,
        Vda5050Order? incomingOrder,
        out Vda5050Order mergedOrder,
        out string reason)
    {
        mergedOrder = null!;
        reason = string.Empty;
        if (incomingOrder == null)
        {
            reason = "order is null";
            return false;
        }
        if (incomingOrder.Nodes == null || incomingOrder.Edges == null)
        {
            reason = incomingOrder.Nodes == null ? "nodes is null" : "edges is null";
            return false;
        }
        if (!string.Equals(currentOrder.OrderId, incomingOrder.OrderId, StringComparison.Ordinal))
        {
            reason = "orderId does not match current order";
            return false;
        }
        if (incomingOrder.OrderUpdateId <= currentOrder.OrderUpdateId)
        {
            reason = "orderUpdateId is not newer";
            return false;
        }

        return OrderUpdateMerger.TryMerge(currentOrder, incomingOrder, out mergedOrder, out reason);
    }

    private static bool ValidateNodesAndEdges(List<Node> nodes, List<Edge> edges, out string reason)
    {
        reason = string.Empty;
        var nodeSequences = new HashSet<int>();
        int previousNodeSequence = int.MinValue;
        foreach (var node in nodes)
        {
            if (node == null)
            {
                reason = "node is null";
                return false;
            }
            if (string.IsNullOrWhiteSpace(node.NodeId))
            {
                reason = "nodeId is empty";
                return false;
            }
            if (node.SequenceId < 0)
            {
                reason = $"node {node.NodeId} has negative sequenceId";
                return false;
            }
            if (!nodeSequences.Add(node.SequenceId))
            {
                reason = $"node sequence {node.SequenceId} repeats";
                return false;
            }
            if (node.SequenceId < previousNodeSequence)
            {
                reason = $"node sequence {node.SequenceId} is out of order";
                return false;
            }
            previousNodeSequence = node.SequenceId;
        }

        var edgeSequences = new HashSet<int>();
        int previousEdgeSequence = int.MinValue;
        foreach (var edge in edges)
        {
            if (edge == null)
            {
                reason = "edge is null";
                return false;
            }
            if (edge.SequenceId < 0)
            {
                reason = $"edge {edge.EdgeId} has negative sequenceId";
                return false;
            }
            if (!edgeSequences.Add(edge.SequenceId))
            {
                reason = $"edge sequence {edge.SequenceId} repeats";
                return false;
            }
            if (edge.SequenceId < previousEdgeSequence)
            {
                reason = $"edge sequence {edge.SequenceId} is out of order";
                return false;
            }
            previousEdgeSequence = edge.SequenceId;
        }

        return true;
    }
}
