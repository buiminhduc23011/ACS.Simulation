using System.Globalization;
using ACS.Simulator.API.Core.Models;

namespace ACS.Simulator.API.Core.Services;

/// <summary>Dựng nodeStates/key publish từ state; tách khỏi actor để test được.</summary>
public static class StateSnapshotBuilder
{
    public static List<NodeState> BuildNodeStates(
        Vda5050Order? order,
        int currentNodeIndex,
        string? lastNodeId,
        int lastNodeSequenceId)
    {
        var result = new List<NodeState>();
        if (order == null || order.Nodes == null) return result;

        int startIndex = Math.Max(0, currentNodeIndex);
        for (int j = startIndex; j < order.Nodes.Count; j++)
        {
            var node = order.Nodes[j];
            // Node vừa tới (trùng lastNode) không còn nằm trong horizon nodeStates.
            if (node.SequenceId == lastNodeSequenceId &&
                !string.IsNullOrWhiteSpace(lastNodeId) &&
                string.Equals(node.NodeId?.Trim(), lastNodeId.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(new NodeState
            {
                NodeId = node.NodeId ?? string.Empty,
                SequenceId = node.SequenceId,
                Released = node.Released,
                NodePosition = node.NodePosition
            });
        }

        return result;
    }

    // Key phải bao phủ mọi field vận hành để không gộp mất thay đổi quan trọng.
    public static string BuildPublishKey(Vda5050State state)
    {
        static string F(double value) => value.ToString("F3", CultureInfo.InvariantCulture);
        var pos = state.AgvPosition;
        return string.Concat(
            state.Driving ? "D" : "d",
            state.Paused ? "P" : "p",
            "|m", state.OperatingMode ?? "",
            "|e", state.Errors.Count, ":", string.Join(";", state.Errors.Select(e => $"{e.ErrorType}/{e.ErrorLevel}/{e.ErrorDescription}")),
            "|s", state.SafetyState?.EStop ?? "", "/", state.SafetyState?.FieldViolation == true ? "1" : "0",
            "|", state.OrderId ?? "",
            "#", state.OrderUpdateId,
            "@", state.LastNodeId ?? "",
            ":", state.LastNodeSequenceId,
            "|", state.NewBaseRequest,
            "|b", state.BatteryState?.BatteryCharge.ToString("F2", CultureInfo.InvariantCulture) ?? "",
            state.BatteryState?.Charging == true ? "C" : "c",
            "|p", pos == null ? "" : $"{F(pos.X)},{F(pos.Y)},{F(pos.Theta)},{pos.MapId},{pos.PositionInitialized}",
            "|v", state.Velocity == null ? "" : $"{F(state.Velocity.Vx)},{F(state.Velocity.Vy)},{F(state.Velocity.Omega)}",
            "|d", F(state.DistanceSinceLastNode),
            "|l", string.Join(";", state.Loads.Select(l => $"{l.LoadId}/{l.LoadType}/{l.LoadPosition}/{l.Weight.ToString("F1", CultureInfo.InvariantCulture)}")),
            "|n", string.Join(";", state.NodeStates.Select(n => $"{n.SequenceId}:{n.NodeId}:{n.Released}")),
            "|g", string.Join(";", state.EdgeStates.Select(e => $"{e.SequenceId}:{e.EdId}:{e.Released}")),
            "|a", string.Join(",", state.ActionStates.Select(a => $"{a.ActionId}:{a.ActionType}:{a.ActionStatus}:{a.ResultDescription}")));
    }
}
