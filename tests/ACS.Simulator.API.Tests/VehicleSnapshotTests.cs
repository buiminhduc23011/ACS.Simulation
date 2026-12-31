using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class VehicleSnapshotTests
{
    [Fact]
    public async Task ProcessOrder_MalformedEmptyOrderThenValidOrder_DoesNotStayBlocked()
    {
        // Arrange
        var agv = CreateAgv();
        await agv.ProcessOrderForTestsAsync(Order("bad", 0, []));

        // Act
        await agv.ProcessOrderForTestsAsync(Order("good", 0, [new Node
        {
            NodeId = "N1",
            SequenceId = 0,
            Released = true,
            NodePosition = new NodePosition { X = 1, Y = 2, MapId = "map" }
        }]));

        // Assert
        var state = agv.GetCurrentStateForTests();
        Assert.DoesNotContain(state.Errors, e => e.ErrorType == "orderError");
        Assert.Equal("good", state.OrderId);
        Assert.True(state.Driving);
    }

    [Fact]
    public async Task GetSnapshot_BeforeStart_ReflectsInitialPoseAndIsNotAffectedByLiveStateMutation()
    {
        // Arrange
        var agv = CreateAgv();

        // Act
        agv.SetPosition(4, 5, 0.5, "map");

        // Assert
        var snapshot = agv.GetSnapshot();
        Assert.Equal(4, snapshot.X);
        Assert.Equal(5, snapshot.Y);
        Assert.False(snapshot.Driving);
        Assert.True(agv.GetCurrentStateForTests().AgvPosition.PositionInitialized);
    }

    private static VirtualAgv CreateAgv()
    {
        var config = new AgvConfiguration
        {
            SerialNumber = "TEST-01",
            Manufacturer = "stivn",
            InitialPosition = new PositionInfo { X = 0, Y = 0, MapId = "map" }
        };
        return new VirtualAgv(
            config,
            new MqttBrokerConfig(),
            new MovementConfig(),
            new StatePublishConfig(),
            new ActionsConfig(),
            NullLogger<VirtualAgv>.Instance,
            new BatteryConfig());
    }

    private static Vda5050Order Order(string id, int updateId, List<Node> nodes) => new()
    {
        OrderId = id,
        OrderUpdateId = updateId,
        Nodes = nodes,
        Edges = [],
        Manufacturer = "stivn",
        SerialNumber = "TEST-01"
    };
}
