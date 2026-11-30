using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

public class NodeTests
{
    // Test doubles: minimal nodes that only declare ports.
    private sealed class BlurLikeNode : PortsOnlyNode
    {
        public BlurLikeNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Result", PortType.Image);
        }
    }

    private sealed class DuplicateInputNode : PortsOnlyNode
    {
        public DuplicateInputNode()
        {
            AddInput("in", "A", PortType.Image);
            AddInput("in", "B", PortType.Image);
        }
    }

    private sealed class SameIdInAndOutNode : PortsOnlyNode
    {
        public SameIdInAndOutNode()
        {
            AddInput("image", "Image", PortType.Image);
            AddOutput("image", "Image", PortType.Image);
        }
    }

    [Fact]
    public void Constructor_DeclaresPortsInOrder()
    {
        var node = new BlurLikeNode();

        Assert.Equal("in", Assert.Single(node.Inputs).Id);
        Assert.Equal("out", Assert.Single(node.Outputs).Id);
    }

    [Fact]
    public void NewNodes_GetUniqueIds()
    {
        Assert.NotEqual(new BlurLikeNode().Id, new BlurLikeNode().Id);
    }

    [Fact]
    public void FindInput_ReturnsPortOrNull()
    {
        var node = new BlurLikeNode();

        Assert.Equal(PortType.Image, node.FindInput("in")?.Type);
        Assert.Null(node.FindInput("out")); // "out" is an output, not an input
        Assert.Null(node.FindInput("IN"));  // ids are case-sensitive
    }

    [Fact]
    public void DuplicatePortId_InSameDirection_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => new DuplicateInputNode());
    }

    [Fact]
    public void SamePortId_InDifferentDirections_IsAllowed()
    {
        var node = new SameIdInAndOutNode();

        Assert.NotNull(node.FindInput("image"));
        Assert.NotNull(node.FindOutput("image"));
    }
}
