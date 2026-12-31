using ACS.Simulator.API.Core.Models;
using ACS.Simulator.API.Core.Services;
using Xunit;

namespace ACS.Simulator.API.Tests;

public sealed class OrderUpdateMergerTests
{
    [Fact]
    public void TryMerge_ExtensionStartingAtAnchor_RetainsPrefixAndAppendsSuffix()
    {
        // Arrange
        var current = Order("ord-1", 0, nodes: [Node("N1", 0), Node("N2", 2), Node("N3", 4)]);
        var incoming = Order("ord-1", 1, nodes: [Node("N2", 2), Node("N3", 4), Node("N4", 6)]);

        // Act
        var ok = OrderUpdateMerger.TryMerge(current, incoming, out var merged, out var reason);

        // Assert
        Assert.True(ok, reason);
        Assert.Equal([0, 2, 4, 6], merged.Nodes.Select(n => n.SequenceId));
        Assert.Equal(1, merged.OrderUpdateId);
        Assert.Equal("N4", merged.Nodes[^1].NodeId);
    }

    [Fact]
    public void TryMerge_UnknownAnchor_ReturnsFalse()
    {
        // Arrange
        var current = Order("ord-1", 0, nodes: [Node("N1", 0), Node("N2", 2)]);
        var incoming = Order("ord-1", 1, nodes: [Node("NX", 8)]);

        // Act
        var ok = OrderUpdateMerger.TryMerge(current, incoming, out _, out var reason);

        // Assert
        Assert.False(ok);
        Assert.Contains("unknown node", reason);
    }

    private static Vda5050Order Order(string id, int updateId, List<Node> nodes) => new()
    {
        OrderId = id,
        OrderUpdateId = updateId,
        Nodes = nodes,
        Edges = []
    };

    private static Node Node(string id, int sequenceId) => new() { NodeId = id, SequenceId = sequenceId };
}
