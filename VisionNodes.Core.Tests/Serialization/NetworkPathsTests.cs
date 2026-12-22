using VisionNodes.Core.Groups;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Serialization;

/// <summary>Project paths to other computers: found before loading, and removable (see NetworkPaths).</summary>
public sealed class NetworkPathsTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    [Theory]
    [InlineData(@"\\server\share\x.png", true)]
    [InlineData("//server/share/x.png", true)]
    [InlineData(@"\\?\UNC\server\share\x.png", true)]
    [InlineData(@"\\.\pipe\something", true)]
    [InlineData(@"\\?\C:\photos\x.png", false)] // a local drive in the long-path syntax
    [InlineData(@"\\.\D:\photos", false)]
    [InlineData(@"\??\UNC\server\share\x.png", true)] // one backslash, but Windows connects to the server
    [InlineData(@"\??\GLOBALROOT\Device\Mup\server\share\x.png", true)]
    [InlineData(@"\??\C:\photos\x.png", false)]
    [InlineData(@"C:\photos\x.png", false)]
    [InlineData("photos/x.png", false)]
    [InlineData(@"\photos", false)]
    [InlineData("", false)]
    public void IsNetworkPath(string path, bool expected) => Assert.Equal(expected, NetworkPaths.IsNetworkPath(path));

    [Theory]
    [InlineData(@"\\server\share\x.png", "server")]
    [InlineData(@"\\?\UNC\fileserver\share\x.png", "fileserver")]
    [InlineData(@"\??\UNC\fileserver\share\x.png", "fileserver")]
    [InlineData(@"\??\GLOBALROOT\Device\x.png", null)]
    [InlineData(@"C:\x.png", null)]
    public void HostOf(string path, string? expected) => Assert.Equal(expected, NetworkPaths.HostOf(path));

    /// <summary>A Load image with <paramref name="file"/>, and a group whose inner Load image reads <paramref name="inner"/>.</summary>
    private static GraphDocument Document(string? file, string? inner)
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = file });
        var innerLoad = graph.AddNode(new LoadImageNode { FilePath = inner });
        var gray = graph.AddNode(new GrayscaleNode());
        Assert.True(graph.Connect(innerLoad.Id, LoadImageNode.OutputPort, gray.Id, GrayscaleNode.InputPort).IsSuccess);
        Grouping.Group(graph, [innerLoad.Id, gray.Id], "Inner");
        return GraphSerializer.ToDocument(graph, Registry, projectDirectory: null);
    }

    [Fact]
    public void Find_ReportsNetworkPaths_AlsoInsideGroups()
    {
        GraphDocument document = Document(@"\\evil\share\a.png", @"\\other\x\b.png");

        IReadOnlyList<NetworkPathUse> found = NetworkPaths.FindAnyOs(document, Registry, projectDirectory: null, projectFile: null);

        Assert.Equal([@"\\evil\share\a.png", @"\\other\x\b.png"], found.Select(f => f.Path).Order());
        Assert.All(found, f => Assert.Equal("Load image", f.NodeName));
    }

    [Fact]
    public void Find_IgnoresLocalPaths_AndTheProjectsOwnServer()
    {
        // A project opened from \\server\projects reads its images from that server: the user chose it.
        GraphDocument document = Document(@"\\server\projects\images\a.png", @"C:\local\b.png");

        Assert.Empty(NetworkPaths.FindAnyOs(document, Registry, null, @"\\SERVER\projects\demo.vnproj"));
        Assert.Single(NetworkPaths.FindAnyOs(document, Registry, null, @"C:\projects\demo.vnproj"));
    }

    [Fact]
    public void Without_EmptiesOnlyThoseParameters_AndTheDocumentStillLoads()
    {
        GraphDocument document = Document(@"\\evil\share\a.png", @"C:\local\b.png");
        IReadOnlyList<NetworkPathUse> found = NetworkPaths.FindAnyOs(document, Registry, null, null);

        GraphDocument cleaned = NetworkPaths.Without(document, found);
        GraphLoadResult loaded = GraphSerializer.FromDocument(cleaned, Registry, projectDirectory: null);

        Assert.Empty(NetworkPaths.FindAnyOs(cleaned, Registry, null, null));
        IEnumerable<LoadImageNode> loads = loaded.Graph.Nodes.OfType<LoadImageNode>()
            .Concat(loaded.Graph.Nodes.OfType<GroupNode>().SelectMany(g => g.Inner.Nodes.OfType<LoadImageNode>()));
        Assert.Equal([null, @"C:\local\b.png"], loads.Select(l => l.FilePath).OrderBy(p => p));
        Assert.Equal(document.Nodes.Count, cleaned.Nodes.Count);
        Assert.Single(NetworkPaths.FindAnyOs(document, Registry, null, null)); // the original is unchanged
    }
}
