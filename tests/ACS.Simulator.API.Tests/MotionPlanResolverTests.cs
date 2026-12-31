using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class MotionPlanResolverTests
{
    [Fact]
    public void Resolve_TangentialZeroHeadingWest_DoesNotReverseAndFollowsTravel()
    {
        // Arrange: ACS gửi cạnh TANGENTIAL orientation=0, xe đứng tại (5,0) đi về phía Tây.
        var node = new Node
        {
            NodeId = "N2",
            NodePosition = new NodePosition { X = 0, Y = 0, Theta = null, MapId = "map" }
        };
        var edge = new Edge { Orientation = 0, OrientationType = "TANGENTIAL" };

        // Act
        var plan = MotionPlanResolver.Resolve(node, edge, currentX: 5, currentY: 0, currentTheta: Math.PI);

        // Assert
        Assert.False(plan.IsReversing);
        Assert.Equal(Math.PI, plan.TargetTheta, precision: 6);
    }

    [Fact]
    public void Resolve_TangentialZeroHeadingNorthEast_DoesNotSnapToEast()
    {
        // Arrange: hướng đi 20° nằm trong nón 45° của hướng Đông, trước đây bị kéo về 0 rad.
        var heading = 20 * Math.PI / 180;
        var node = new Node
        {
            NodeId = "N2",
            NodePosition = new NodePosition { X = 10 * Math.Cos(heading), Y = 10 * Math.Sin(heading), MapId = "map" }
        };
        var edge = new Edge { Orientation = 0, OrientationType = "TANGENTIAL" };

        // Act
        var plan = MotionPlanResolver.Resolve(node, edge, currentX: 0, currentY: 0, currentTheta: 0);

        // Assert
        Assert.False(plan.IsReversing);
        Assert.Equal(heading, plan.TargetTheta, precision: 6);
    }

    [Fact]
    public void Resolve_GlobalHeadingEastWhileTravelingWest_Reverses()
    {
        // Arrange
        var node = new Node
        {
            NodeId = "N2",
            NodePosition = new NodePosition { X = 0, Y = 0, MapId = "map" }
        };
        var edge = new Edge { Orientation = 0, OrientationType = "GLOBAL" };

        // Act
        var plan = MotionPlanResolver.Resolve(node, edge, currentX: 5, currentY: 0, currentTheta: 0);

        // Assert
        Assert.True(plan.IsReversing);
        Assert.Equal(0, plan.TargetTheta, precision: 6);
    }
}
