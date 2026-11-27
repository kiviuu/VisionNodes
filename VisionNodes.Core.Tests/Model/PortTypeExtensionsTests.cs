using VisionNodes.Core.Model;

namespace VisionNodes.Core.Tests.Model;

public class PortTypeExtensionsTests
{
    // [Theory] + [InlineData] = one test method run once per data row.
    // Here it doubles as a readable compatibility table.
    [Theory]
    [InlineData(PortType.Image, PortType.Image, true)]
    [InlineData(PortType.GrayImage, PortType.Image, true)]
    [InlineData(PortType.BinaryMask, PortType.Image, true)]
    [InlineData(PortType.BinaryMask, PortType.GrayImage, true)]
    [InlineData(PortType.Image, PortType.GrayImage, false)]
    [InlineData(PortType.GrayImage, PortType.BinaryMask, false)]
    [InlineData(PortType.Labels, PortType.Image, false)]
    [InlineData(PortType.Labels, PortType.Labels, true)]
    [InlineData(PortType.Number, PortType.Image, false)]
    [InlineData(PortType.Number, PortType.Number, true)]
    public void CanConnectTo_FollowsTypeHierarchy(PortType source, PortType target, bool expected)
    {
        Assert.Equal(expected, source.CanConnectTo(target));
    }
}
