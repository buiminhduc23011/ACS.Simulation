using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class Vda5050ConformanceTests
{
    private const string OrderTopic = "uagv/v2/ACME/AGV-01/order";
    private const string InstantTopic = "uagv/v2/ACME/AGV-01/instantActions";
    private static readonly DateTime Now = new(2026, 12, 31, 10, 0, 0, DateTimeKind.Utc);

    [Fact]
    public void ValidOrder_NoFindings()
    {
        var findings = Vda5050ConformanceChecks.ValidateOrder(ValidOrder(), Now);
        Assert.Empty(findings);
    }

    [Fact]
    public void StaticChecks_CatchEdgeChainParityReleasedAndActionDuplicates()
    {
        var order = ValidOrder();
        order.Edges[0].EndNodeId = "N3"; // sai chain (phải là N1)
        order.Nodes[1].SequenceId = 3;   // node phải chẵn, tạo gap + trùng với edge? 
        order.Nodes[2].Released = false; // node cuối unreleased
        order.Nodes[2].SequenceId = 4;
        order.Nodes[2].Released = true;  // released sau unreleased -> vi phạm
        order.Nodes[0].Actions.Add(new VdaAction { ActionId = "a1", ActionType = "pick", BlockingType = "SUPER" });

        var findings = Vda5050ConformanceChecks.ValidateOrder(order, Now);

        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-EDGE-CHAIN");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-SEQ-PARITY");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-RELEASED-ORDER");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-ACTION-BLOCKING");
    }

    [Fact]
    public void Lifecycle_UpdateIdGapAndBadAnchor_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var baseOrder = ValidOrder();
        Assert.Empty(tracker.OnOrderMessage(OrderTopic, baseOrder, Now));

        var gap = ValidOrder(orderUpdateId: 2, headerId: 2);
        var gapFindings = tracker.OnOrderMessage(OrderTopic, gap, Now.AddSeconds(1));
        Assert.Contains(gapFindings, f => f.RuleId == "VDA-ORD-UPDATEID-GAP");
        // anchor vẫn hợp lệ: update bắt đầu từ N0 nên lifecycle vẫn nhận.
        Assert.DoesNotContain(gapFindings, f => f.RuleId == "VDA-ORD-UPDATE-ANCHOR");

        var badAnchor = ValidOrder(orderUpdateId: 3, headerId: 3);
        badAnchor.Nodes = [Node("NX", 4, true)];
        badAnchor.Edges = [];
        var anchorFindings = tracker.OnOrderMessage(OrderTopic, badAnchor, Now.AddSeconds(2));
        Assert.Contains(anchorFindings, f => f.RuleId == "VDA-ORD-UPDATE-ANCHOR");
    }

    [Fact]
    public void Lifecycle_UpdateRemovingReleasedNode_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var baseOrder = ValidOrder();
        baseOrder.Nodes[1].Released = true;   // N1/2 released
        baseOrder.Edges[0].Released = true;   // E1/1 released
        tracker.OnOrderMessage(OrderTopic, baseOrder, Now);

        var update = ValidOrder(orderUpdateId: 1, headerId: 2);
        update.Nodes = [Node("N0", 0, true)]; // xóa node released N1/2 và edge E1
        update.Edges = [];
        var findings = tracker.OnOrderMessage(OrderTopic, update, Now.AddSeconds(1));

        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-UPDATE-RELEASED");
    }

    [Fact]
    public void Lifecycle_NewOrderWithNonZeroUpdateId_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var findings = tracker.OnOrderMessage(OrderTopic, ValidOrder(orderUpdateId: 3, headerId: 1), Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-NEW-UPDATEID");
    }

    [Fact]
    public void Lifecycle_DuplicateHeaderSameContent_IsWarningOnly()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);
        var findings = tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now.AddSeconds(1));
        Assert.Single(findings);
        Assert.Equal("VDA-ORD-HEADER-DUP", findings[0].RuleId);
        Assert.Equal("WARNING", findings[0].Severity);
    }

    [Fact]
    public void Header_DecreasingHeaderId_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        tracker.OnOrderMessage(OrderTopic, ValidOrder(headerId: 5), Now);
        var findings = tracker.OnOrderMessage(OrderTopic, ValidOrder(orderUpdateId: 1, headerId: 4), Now.AddSeconds(1));
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-HEADER-ORDER");
    }

    [Fact]
    public void TopicIdentity_MismatchSerial_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var order = ValidOrder();
        order.SerialNumber = "OTHER";
        var findings = tracker.OnOrderMessage(OrderTopic, order, Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-TOPIC");
    }

    [Fact]
    public void Version_Not20_Reported()
    {
        var order = ValidOrder();
        order.Version = "2.1.0";
        var findings = Vda5050ConformanceChecks.ValidateOrder(order, Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-VERSION");
    }

    [Fact]
    public void InstantActions_CancelThenUpdateForSameOrder_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);
        var cancel = new Vda5050InstantActions
        {
            HeaderId = 1,
            Timestamp = Now.ToString("o"),
            Version = "2.0.0",
            Manufacturer = "ACME",
            SerialNumber = "AGV-01",
            Actions = [new VdaAction { ActionId = "c1", ActionType = "cancelOrder", BlockingType = "HARD" }]
        };
        Assert.Empty(tracker.OnInstantActionsMessage(InstantTopic, cancel, Now.AddSeconds(1)));

        var findings = tracker.OnOrderMessage(OrderTopic, ValidOrder(orderUpdateId: 1, headerId: 2), Now.AddSeconds(2));
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-AFTER-CANCEL");
    }

    [Fact]
    public void StaticChecks_CatchHeaderPositionTrajectoryAndActionParameters()
    {
        var order = ValidOrder();
        order.HeaderId = -1;
        order.Nodes[0].NodePosition!.MapId = "";
        order.Nodes[1].NodePosition!.Theta = 5.0;
        order.Edges[0].Trajectory = new Trajectory
        {
            Degree = 2,
            KnotVector = [0, 1],
            ControlPoints = [new ControlPoint { X = 0, Y = 0, Weight = 0 }, new ControlPoint { X = 1, Y = 1 }]
        };
        order.Nodes[0].Actions.Add(new VdaAction
        {
            ActionId = "a-param",
            ActionType = "pick",
            BlockingType = "HARD",
            ActionParameters =
            [
                new ActionParameter { Key = "k1", Value = "1" },
                new ActionParameter { Key = "k1", Value = "2" },
                new ActionParameter { Key = "", Value = "3" }
            ]
        });
        order.Nodes[0].SequenceId = 1; // phá parity để chắc chắn vẫn bắt rule cũ

        var findings = Vda5050ConformanceChecks.ValidateOrder(order, Now);

        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-HEADER-NEGATIVE");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-MAP-EMPTY");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-NODE-THETA");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-TRAJECTORY-KNOT-COUNT");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-TRAJECTORY-WEIGHT");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-ACTION-PARAM-DUP");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-ACTION-PARAM-KEY");
    }

    [Fact]
    public void StaticChecks_TimestampSkewAndArrayOrder()
    {
        var order = ValidOrder();
        order.Timestamp = Now.AddHours(-2).ToString("o");
        order.Nodes = [order.Nodes[2], order.Nodes[0], order.Nodes[1]];
        var findings = Vda5050ConformanceChecks.ValidateOrder(order, Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-TIMESTAMP-SKEW");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-ARRAY-ORDER");
    }

    [Fact]
    public void Lifecycle_UpdateAnchorNotDecisionPoint_ReportedOncePerOrder()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var baseOrder = ValidOrder();
        baseOrder.Nodes[1].Released = true; // base tới N1/2 (decision point seq 2)
        tracker.OnOrderMessage(OrderTopic, baseOrder, Now);

        var update = ValidOrder(orderUpdateId: 1, headerId: 2); // anchor N0/0, không phải decision point N1/2
        var findings = tracker.OnOrderMessage(OrderTopic, update, Now.AddSeconds(1));
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-UPDATE-ANCHOR-DECISION");

        var update2 = ValidOrder(orderUpdateId: 2, headerId: 3);
        var findings2 = tracker.OnOrderMessage(OrderTopic, update2, Now.AddSeconds(2));
        Assert.DoesNotContain(findings2, f => f.RuleId == "VDA-ORD-UPDATE-ANCHOR-DECISION");
    }

    [Fact]
    public void Lifecycle_StitchingNodeChanged_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);
        var update = ValidOrder(orderUpdateId: 1, headerId: 2);
        update.Nodes[0].NodePosition!.X = 99;
        var findings = tracker.OnOrderMessage(OrderTopic, update, Now.AddSeconds(1));
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-UPDATE-ANCHOR-CHANGED");
    }

    [Fact]
    public void Lifecycle_ReleasedNodeContentChanged_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        var baseOrder = ValidOrder();
        baseOrder.Nodes[1].Released = true;
        baseOrder.Nodes[2].Released = true;
        tracker.OnOrderMessage(OrderTopic, baseOrder, Now);

        var update = ValidOrder(orderUpdateId: 1, headerId: 2);
        update.Nodes[2].Released = true;
        update.Nodes[2].NodePosition!.X = 123;
        var findings = tracker.OnOrderMessage(OrderTopic, update, Now.AddSeconds(1));
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-UPDATE-RELEASED-CHANGED");
    }

    [Fact]
    public void Lifecycle_NewOrderWhileActiveAndUpdateBeforeLastNode_Reported()
    {
        var runtime = AgvRuntimeInfo.Unknown;
        var tracker = new OrderConformanceTracker("AGV-01", "ACME", runtimeInfoProvider: () => runtime);
        tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);

        runtime = new AgvRuntimeInfo("AUTOMATIC", true, true, "order-1", 0, "N1", 2);
        var newOrder = ValidOrder(headerId: 2);
        newOrder.OrderId = "order-2";
        var newFindings = tracker.OnOrderMessage(OrderTopic, newOrder, Now.AddSeconds(1));
        Assert.Contains(newFindings, f => f.RuleId == "VDA-ORD-NEW-WHILE-ACTIVE");

        var update = ValidOrder(orderUpdateId: 1, headerId: 3); // anchor N0/0 < lastNode N1/2
        update.OrderId = "order-2";
        var updateFindings = tracker.OnOrderMessage(OrderTopic, update, Now.AddSeconds(2));
        Assert.Contains(updateFindings, f => f.RuleId == "VDA-ORD-UPDATE-BEFORE-LASTNODE");
    }

    [Fact]
    public void Lifecycle_ManualModeAndUninitializedPosition_Reported()
    {
        var runtime = new AgvRuntimeInfo("MANUAL", false, false, "", 0, "", 0);
        var tracker = new OrderConformanceTracker("AGV-01", "ACME", runtimeInfoProvider: () => runtime);
        var findings = tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-MODE");
        Assert.Contains(findings, f => f.RuleId == "VDA-ORD-POSITION-UNINIT");
    }

    [Fact]
    public void InstantActions_RepeatedActionIdAcrossMessages_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        Vda5050InstantActions Msg(int headerId) => new()
        {
            HeaderId = headerId,
            Timestamp = Now.ToString("o"),
            Version = "2.0.0",
            Manufacturer = "ACME",
            SerialNumber = "AGV-01",
            Actions = [new VdaAction { ActionId = "same-id", ActionType = "startPause", BlockingType = "HARD" }]
        };

        Assert.Empty(tracker.OnInstantActionsMessage(InstantTopic, Msg(1), Now));
        var findings = tracker.OnInstantActionsMessage(InstantTopic, Msg(2), Now.AddSeconds(1));
        Assert.Contains(findings, f => f.RuleId == "VDA-IA-ACTION-REPEAT");
    }

    [Fact]
    public void HeaderId_LargeUint32_Accepted_OverflowRejected()
    {
        var valid = ValidOrder();
        valid.HeaderId = uint.MaxValue;
        Assert.DoesNotContain(Vda5050ConformanceChecks.ValidateOrder(valid, Now), f => f.RuleId.StartsWith("VDA-ORD-HEADER"));

        var tooLarge = ValidOrder();
        tooLarge.HeaderId = (long)uint.MaxValue + 1;
        Assert.Contains(Vda5050ConformanceChecks.ValidateOrder(tooLarge, Now),
            f => f.RuleId == "VDA-ORD-HEADER-RANGE");
    }

    [Fact]
    public void StateChecks_CatchInvalidStateAndPassValidState()
    {
        var valid = new Vda5050State
        {
            HeaderId = 1,
            Timestamp = Now.ToString("o"),
            Version = "2.0.0",
            Manufacturer = "ACME",
            SerialNumber = "AGV-01",
            OperatingMode = "AUTOMATIC",
            AgvPosition = new AgvPosition { X = 1, Y = 2, Theta = 0, MapId = "map1", PositionInitialized = true },
            BatteryState = new BatteryState { BatteryCharge = 50, Reach = 1000 },
            SafetyState = new SafetyState { EStop = "NONE" }
        };
        Assert.Empty(Vda5050StateConformanceChecks.ValidateState(valid, Now));

        valid.Paused = true;
        valid.Driving = true;
        valid.BatteryState.BatteryCharge = 150;
        valid.ActionStates = [new ActionState { ActionId = "a1", ActionType = "pick", ActionStatus = "BOGUS" }];
        var findings = Vda5050StateConformanceChecks.ValidateState(valid, Now);
        Assert.Contains(findings, f => f.RuleId == "VDA-STATE-PAUSED-DRIVING");
        Assert.Contains(findings, f => f.RuleId == "VDA-STATE-BATTERY");
        Assert.Contains(findings, f => f.RuleId == "VDA-STATE-ACTION");
    }

    [Fact]
    public void RejectedOrder_ResendAndTimeout_Reported()
    {
        var tracker = new OrderConformanceTracker("AGV-01", "ACME");
        tracker.OnOrderMessage(OrderTopic, ValidOrder(), Now);

        var rejected = ValidOrder(orderUpdateId: 1, headerId: 2);
        tracker.OnAgvRejectedOrder(rejected, "bad update", Now.AddSeconds(1));
        var resendFindings = tracker.OnOrderMessage(OrderTopic, rejected, Now.AddSeconds(2));
        Assert.Contains(resendFindings, f => f.RuleId == "VDA-ORD-RESEND-REJECTED");

        Assert.Empty(tracker.CheckPendingTimeouts(Now.AddSeconds(5)));
        var timeoutFindings = tracker.CheckPendingTimeouts(Now.AddSeconds(2 + OrderConformanceTracker.NewBaseTimeoutSeconds + 1));
        Assert.Contains(timeoutFindings, f => f.RuleId == "VDA-AGV-NEWBASE-TIMEOUT");
        Assert.Empty(tracker.CheckPendingTimeouts(Now.AddSeconds(30)));

        // Master gửi base mới hợp lệ thì pending được giải phóng, không timeout nữa.
        var tracker2 = new OrderConformanceTracker("AGV-01", "ACME");
        tracker2.OnOrderMessage(OrderTopic, ValidOrder(), Now);
        tracker2.OnAgvRejectedOrder(ValidOrder(orderUpdateId: 1, headerId: 2), "bad", Now.AddSeconds(1));
        var fixedUpdate = ValidOrder(orderUpdateId: 2, headerId: 3);
        tracker2.OnOrderMessage(OrderTopic, fixedUpdate, Now.AddSeconds(3));
        Assert.Empty(tracker2.CheckPendingTimeouts(Now.AddSeconds(30)));
    }

    private static Vda5050Order ValidOrder(int orderUpdateId = 0, int headerId = 1)
    {
        var orderId = "order-1";
        return new Vda5050Order
        {
            HeaderId = headerId,
            Timestamp = Now.ToString("o"),
            Version = "2.0.0",
            Manufacturer = "ACME",
            SerialNumber = "AGV-01",
            OrderId = orderId,
            OrderUpdateId = orderUpdateId,
            Nodes =
            [
                Node("N0", 0, true),
                Node("N1", 2, false),
                Node("N2", 4, false)
            ],
            Edges =
            [
                Edge("E1", 1, "N0", "N1", true),
                Edge("E3", 3, "N1", "N2", false)
            ]
        };
    }

    private static Node Node(string id, int seq, bool released) => new()
    {
        NodeId = id,
        SequenceId = seq,
        Released = released,
        NodePosition = new NodePosition { X = seq, Y = 0, MapId = "map1" },
        Actions = []
    };

    private static Edge Edge(string id, int seq, string start, string end, bool released) => new()
    {
        EdgeId = id,
        SequenceId = seq,
        Released = released,
        StartNodeId = start,
        EndNodeId = end,
        Actions = []
    };
}
