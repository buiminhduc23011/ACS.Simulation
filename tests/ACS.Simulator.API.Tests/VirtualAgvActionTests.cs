using System.Diagnostics;
using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class VirtualAgvActionTests
{
    [Fact]
    public async Task ProcessOrder_NodeAction_DoesNotBlockAndFinishesAfterDeadline()
    {
        var agv = CreateAgv();
        var order = Order("o-wait", [new Node
        {
            NodeId = "N1",
            SequenceId = 0,
            Released = true,
            Actions = [new VdaAction
            {
                ActionId = "wait-1",
                ActionType = "WAIT",
                BlockingType = "HARD",
                ActionParameters = [new ActionParameter { Key = "duration", Value = 5000 }]
            }]
        }]);

        var sw = Stopwatch.StartNew();
        await agv.ProcessOrderForTestsAsync(order);
        sw.Stop();

        Assert.True(sw.ElapsedMilliseconds < 500, $"ProcessOrder blocked for {sw.ElapsedMilliseconds}ms");
        Assert.Equal("WAITING", agv.GetActionStatusForTests("wait-1"));
        Assert.Equal(1, agv.PendingActionCountForTests);

        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromSeconds(6));
        Assert.Equal("FINISHED", agv.GetActionStatusForTests("wait-1"));
        Assert.Equal(0, agv.PendingActionCountForTests);
    }

    [Fact]
    public async Task ActionHold_KeepsWaitingUntilReleased_ThenFinishes()
    {
        var agv = CreateAgv();
        agv.SetHoldActions(true);
        await agv.ProcessOrderForTestsAsync(Order("o-hold", [new Node
        {
            NodeId = "N1",
            SequenceId = 0,
            Released = true,
            Actions = [new VdaAction
            {
                ActionId = "wait-hold",
                ActionType = "WAIT",
                BlockingType = "HARD",
                ActionParameters = [new ActionParameter { Key = "duration", Value = "10" }]
            }]
        }]));

        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("WAITING", agv.GetActionStatusForTests("wait-hold"));

        agv.SetHoldActions(false);
        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromSeconds(2));
        Assert.Equal("FINISHED", agv.GetActionStatusForTests("wait-hold"));
    }

    [Fact]
    public async Task PickAction_AppliesLoadBeforeFinished()
    {
        var agv = CreateAgv(new ActionsConfig { LiftDurationMs = 10, LowerDurationMs = 10, GenericActionDurationMs = 10, LoadStateDelayMs = 20 });
        await agv.ProcessOrderForTestsAsync(Order("o-pick", [new Node
        {
            NodeId = "N1",
            SequenceId = 0,
            Released = true,
            Actions = [new VdaAction { ActionId = "pick-1", ActionType = "PICK", BlockingType = "HARD" }]
        }]));

        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromMilliseconds(15));
        Assert.Equal("RUNNING", agv.GetActionStatusForTests("pick-1"));
        Assert.Empty(agv.GetLoadsForTests());

        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromMilliseconds(100));
        Assert.Equal("FINISHED", agv.GetActionStatusForTests("pick-1"));
        Assert.Single(agv.GetLoadsForTests());
    }

    [Fact]
    public async Task CancelToken_FailsScheduledActionWithoutFinishing()
    {
        var agv = CreateAgv();
        await agv.ProcessOrderForTestsAsync(Order("o-cancel", [new Node
        {
            NodeId = "N1",
            SequenceId = 0,
            Released = true,
            Actions = [new VdaAction { ActionId = "pick-cancel", ActionType = "PICK", BlockingType = "HARD" }]
        }]));

        agv.CancelActionTokenForTests();
        await agv.AdvanceActionsForTestsAsync(TimeSpan.FromSeconds(5));

        Assert.Equal("FAILED", agv.GetActionStatusForTests("pick-cancel"));
        Assert.Empty(agv.GetLoadsForTests());
        Assert.Equal(0, agv.PendingActionCountForTests);
    }

    [Fact]
    public async Task DuplicateInstantAction_SameActionId_ExecutesOnce()
    {
        var agv = CreateAgv();
        await agv.ProcessInstantActionForTestsAsync("pick", "dup-pick");
        await agv.ProcessInstantActionForTestsAsync("pick", "dup-pick");

        var state = agv.GetCurrentStateForTests();
        Assert.Single(state.ActionStates, a => a.ActionId == "dup-pick");
        Assert.Single(state.Loads);
    }

    [Fact]
    public async Task ArrivalNodeStates_ExcludeJustPassedNode()
    {
        var agv = CreateAgv();
        await agv.ProcessOrderForTestsAsync(Order("o-arrive",
        [
            new Node
            {
                NodeId = "N1", SequenceId = 0, Released = true,
                NodePosition = new NodePosition { X = 0, Y = 0, MapId = "map" }
            },
            new Node
            {
                NodeId = "N2", SequenceId = 2, Released = true,
                NodePosition = new NodePosition { X = 5, Y = 0, MapId = "map" }
            }
        ]));

        // Xe đã đứng tại N1 nên tick đầu tiên hoàn tất node N1.
        await agv.RunMovementTickForTestsAsync();

        var state = agv.GetCurrentStateForTests();
        Assert.Equal("N1", state.LastNodeId);
        Assert.DoesNotContain(state.NodeStates, n => n.NodeId == "N1");
        Assert.Contains(state.NodeStates, n => n.NodeId == "N2");
    }

    [Fact]
    public async Task ConfigAndHoldFlags_WhenStopped_UpdateSnapshotImmediately()
    {
        var agv = CreateAgv();
        agv.SetHoldActions(true);
        agv.SetOrderEchoDelay(12);
        agv.SetMotionConfig(2.5, 1.2, 1.1);
        var snapshot = agv.GetSnapshot();

        Assert.True(snapshot.IsHoldingActions);
        Assert.Equal(12, snapshot.OrderEchoDelaySeconds);
        Assert.Equal(2.5, snapshot.MaxSpeed);
        Assert.Equal(1.2, snapshot.Acceleration);
        Assert.Equal(1.1, snapshot.Deceleration);

        var modeChanged = await agv.SetOperatingModeAsync("MANUAL");
        Assert.True(modeChanged);
        Assert.Equal("MANUAL", agv.GetSnapshot().OperatingMode);
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Snapshot_IsImmutableCloneOfState()
    {
        var agv = CreateAgv();
        await agv.ProcessInstantActionForTestsAsync("pick", "snap-pick");
        var snapshot = agv.GetSnapshot();
        var state = agv.GetCurrentStateForTests();
        state.Loads.Clear();

        Assert.Single(snapshot.Loads);
        Assert.True(agv.CurrentState.AgvPosition != null);
    }

    private static VirtualAgv CreateAgv(ActionsConfig? actionsConfig = null)
    {
        var config = new AgvConfiguration
        {
            SerialNumber = "TEST-ACT",
            Manufacturer = "stivn",
            InitialPosition = new PositionInfo { X = 0, Y = 0, MapId = "map" }
        };
        return new VirtualAgv(
            config,
            new MqttBrokerConfig(),
            new MovementConfig(),
            new StatePublishConfig(),
            actionsConfig ?? new ActionsConfig(),
            NullLogger<VirtualAgv>.Instance,
            new BatteryConfig());
    }

    private static Vda5050Order Order(string id, List<Node> nodes) => new()
    {
        OrderId = id,
        OrderUpdateId = 0,
        Nodes = nodes,
        Edges = [],
        Manufacturer = "stivn",
        SerialNumber = "TEST-ACT"
    };
}
