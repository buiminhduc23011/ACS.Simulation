using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using ACS.Simulator.API.Core.Utils;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class OrderValidatorTests
{
    [Fact]
    public void ValidateNewOrder_NullNodesOrEdges_Rejected()
    {
        var order = new Vda5050Order { OrderId = "o1", Nodes = null!, Edges = [] };
        Assert.False(OrderValidator.TryValidateNewOrder(order, out var reason));
        Assert.Contains("nodes", reason);

        order = new Vda5050Order { OrderId = "o1", Nodes = [Node("N1", 0)], Edges = null! };
        Assert.False(OrderValidator.TryValidateNewOrder(order, out reason));
        Assert.Contains("edges", reason);
    }

    [Fact]
    public void ValidateNewOrder_DuplicateOrOutOfOrderSequence_Rejected()
    {
        var duplicate = new Vda5050Order
        {
            OrderId = "o1",
            Nodes = [Node("N1", 0), Node("N2", 0)],
            Edges = []
        };
        Assert.False(OrderValidator.TryValidateNewOrder(duplicate, out var reason));
        Assert.Contains("repeats", reason);

        var outOfOrder = new Vda5050Order
        {
            OrderId = "o1",
            Nodes = [Node("N1", 2), Node("N2", 0)],
            Edges = []
        };
        Assert.False(OrderValidator.TryValidateNewOrder(outOfOrder, out reason));
        Assert.Contains("out of order", reason);
    }

    [Fact]
    public void ValidateUpdate_AnchorMissing_RejectedByMerger()
    {
        var current = new Vda5050Order
        {
            OrderId = "o1",
            OrderUpdateId = 0,
            Nodes = [Node("N1", 0), Node("N2", 2)],
            Edges = []
        };
        var incoming = new Vda5050Order
        {
            OrderId = "o1",
            OrderUpdateId = 1,
            Nodes = [Node("NX", 4)],
            Edges = []
        };

        Assert.False(OrderValidator.TryValidateUpdate(current, incoming, out _, out var reason));
        Assert.Contains("unknown node", reason);
    }

    private static Node Node(string id, int seq) => new() { NodeId = id, SequenceId = seq, Released = true };
}

public sealed class StateSnapshotBuilderTests
{
    [Fact]
    public void BuildNodeStates_ExcludesPassedNode_AndKeepsFutureNodes()
    {
        var order = new Vda5050Order
        {
            OrderId = "o1",
            Nodes = [Node("N1", 0), Node("N2", 2), Node("N3", 4)],
            Edges = []
        };

        var states = StateSnapshotBuilder.BuildNodeStates(order, currentNodeIndex: 0, lastNodeId: "N1", lastNodeSequenceId: 0);

        Assert.Collection(states,
            n => Assert.Equal("N2", n.NodeId),
            n => Assert.Equal("N3", n.NodeId));
    }

    [Fact]
    public void BuildPublishKey_ChangesWhenOperationalFieldChanges()
    {
        var state = new Vda5050State
        {
            OrderId = "o1",
            OrderUpdateId = 0,
            LastNodeId = "N1",
            NodeStates = [new NodeState { NodeId = "N2", SequenceId = 2, Released = true }],
            ActionStates = [new ActionState { ActionId = "a1", ActionType = "wait", ActionStatus = "WAITING" }],
            Loads = []
        };
        var baseKey = StateSnapshotBuilder.BuildPublishKey(state);

        state.ActionStates[0].ActionStatus = "FINISHED";
        var actionKey = StateSnapshotBuilder.BuildPublishKey(state);
        Assert.NotEqual(baseKey, actionKey);

        state.NodeStates.Clear();
        var nodeKey = StateSnapshotBuilder.BuildPublishKey(state);
        Assert.NotEqual(actionKey, nodeKey);

        state.Loads.Add(new Load { LoadId = "L1", LoadType = "pallet", LoadPosition = "center", Weight = 10 });
        var loadKey = StateSnapshotBuilder.BuildPublishKey(state);
        Assert.NotEqual(nodeKey, loadKey);
    }

    private static Node Node(string id, int seq) => new() { NodeId = id, SequenceId = seq, Released = true };
}

public sealed class ActionBlockingTypeTests
{
    [Fact]
    public void Normalize_SafetyActions_AlwaysNone()
    {
        var front = new VdaAction { ActionType = AcsNodeActionType.DisableSafetyFront, BlockingType = "HARD" };
        var rear = new VdaAction { ActionType = AcsNodeActionType.DisableSafetyRear, BlockingType = "" };
        Assert.Equal("NONE", ActionBlockingType.Normalize(front));
        Assert.Equal("NONE", ActionBlockingType.Normalize(rear));
        Assert.False(ActionBlockingType.IsHard(front));
    }

    [Fact]
    public void Normalize_UnknownOrDefault_IsHard()
    {
        Assert.Equal("HARD", ActionBlockingType.Normalize(new VdaAction { ActionType = "pick", BlockingType = "" }));
        Assert.Equal("SOFT", ActionBlockingType.Normalize(new VdaAction { ActionType = "pick", BlockingType = "soft" }));
        Assert.True(ActionBlockingType.IsHard(new VdaAction { ActionType = "pick" }));
    }
}

public sealed class CurveUtilsTests
{
    [Fact]
    public void Trajectory_NurbsEndpointsAndWeightAffectCurve()
    {
        var start = (X: 0.0, Y: 0.0);
        var end = (X: 10.0, Y: 0.0);
        var control = new Trajectory
        {
            Degree = 2,
            KnotVector = [0, 0, 0, 1, 1, 1],
            ControlPoints =
            [
                new ControlPoint { X = 0, Y = 0, Weight = 1 },
                new ControlPoint { X = 5, Y = 8, Weight = 1 },
                new ControlPoint { X = 10, Y = 0, Weight = 1 }
            ]
        };
        var heavy = new Trajectory
        {
            Degree = 2,
            KnotVector = [0, 0, 0, 1, 1, 1],
            ControlPoints =
            [
                new ControlPoint { X = 0, Y = 0, Weight = 1 },
                new ControlPoint { X = 5, Y = 8, Weight = 10 },
                new ControlPoint { X = 10, Y = 0, Weight = 1 }
            ]
        };

        var normal = CurveUtils.GenerateTrajectoryPoints(control, start.X, start.Y, end.X, end.Y, 20);
        var weighted = CurveUtils.GenerateTrajectoryPoints(heavy, start.X, start.Y, end.X, end.Y, 20);

        Assert.Equal(start, normal[0]);
        Assert.Equal(end, normal[^1]);
        Assert.True(normal.Max(p => p.Y) > 1.0);
        Assert.True(weighted.Max(p => p.Y) > normal.Max(p => p.Y));
    }

    [Fact]
    public void Trajectory_InvalidKnotVector_FallsBackToClampedCurve()
    {
        var trajectory = new Trajectory
        {
            Degree = 2,
            KnotVector = [],
            ControlPoints =
            [
                new ControlPoint { X = 0, Y = 0 },
                new ControlPoint { X = 5, Y = 5 },
                new ControlPoint { X = 10, Y = 0 }
            ]
        };

        var points = CurveUtils.GenerateTrajectoryPoints(trajectory, 0, 0, 10, 0, 10);

        Assert.Equal(11, points.Count);
        Assert.Equal((0, 0), points[0]);
        Assert.Equal((10, 0), points[^1]);
    }
}
