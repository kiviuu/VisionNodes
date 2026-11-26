using System.Text.Json;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Serialization;

// IDisposable on a test class = per-test setup/teardown in xUnit
// (a fresh instance is created for every [Fact]).
public sealed class GraphDocumentFileTests : IDisposable
{
    private readonly string _directory =
        Path.Combine(Path.GetTempPath(), "VisionNodes.Tests", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_directory))
        {
            Directory.Delete(_directory, recursive: true);
        }
    }

    private static GraphDocument CreateSampleDocument()
    {
        var load = Guid.NewGuid();
        var blur = Guid.NewGuid();
        return new GraphDocument
        {
            Nodes =
            [
                new NodeDocument { Id = load, TypeId = "io.load", X = 10, Y = 20,
                    State = JsonSerializer.SerializeToElement(new { path = "images/a.png" }) },
                new NodeDocument { Id = blur, TypeId = "filter.gaussian", X = 200, Y = 20,
                    State = JsonSerializer.SerializeToElement(new { sigma = 1.5 }) }
            ],
            Connections =
            [
                new ConnectionDocument { SourceNodeId = load, SourcePortId = "out",
                    TargetNodeId = blur, TargetPortId = "in" }
            ]
        };
    }

    [Fact]
    public async Task SaveThenLoad_RoundTripsDocument()
    {
        string path = Path.Combine(_directory, "project.vngraph");
        GraphDocument original = CreateSampleDocument();

        await GraphDocumentFile.SaveAsync(path, original);
        GraphDocument loaded = await GraphDocumentFile.LoadAsync(path);

        Assert.Equal(2, loaded.Nodes.Count);
        Assert.Equal(original.Nodes[1].Id, loaded.Nodes[1].Id);
        Assert.Equal("filter.gaussian", loaded.Nodes[1].TypeId);
        Assert.Equal(1.5, loaded.Nodes[1].State.GetProperty("sigma").GetDouble());
        Assert.Single(loaded.Connections);
        Assert.False(File.Exists(path + ".tmp"));
    }

    [Fact]
    public async Task Load_InvalidJson_ThrowsInvalidDataException()
    {
        Directory.CreateDirectory(_directory);
        string path = Path.Combine(_directory, "broken.vngraph");
        await File.WriteAllTextAsync(path, "{ not json");

        await Assert.ThrowsAsync<InvalidDataException>(() => GraphDocumentFile.LoadAsync(path));
    }

    [Fact]
    public void Validate_DuplicatedNodeId_Throws()
    {
        GraphDocument document = CreateSampleDocument();
        var duplicate = new NodeDocument
        {
            Id = document.Nodes[0].Id, TypeId = "io.load",
            State = JsonSerializer.SerializeToElement(new { })
        };
        document.Nodes.Add(duplicate);

        Assert.Throws<InvalidDataException>(() => GraphDocumentFile.Validate(document));
    }

    [Fact]
    public void Validate_ConnectionToMissingNode_Throws()
    {
        GraphDocument document = CreateSampleDocument();
        document.Connections.Add(new ConnectionDocument
        {
            SourceNodeId = Guid.NewGuid(), SourcePortId = "out",
            TargetNodeId = document.Nodes[1].Id, TargetPortId = "in"
        });

        Assert.Throws<InvalidDataException>(() => GraphDocumentFile.Validate(document));
    }

    [Fact]
    public void Validate_UnsupportedVersion_Throws()
    {
        var document = new GraphDocument { FormatVersion = 999 };

        Assert.Throws<NotSupportedException>(() => GraphDocumentFile.Validate(document));
    }

    [Fact]
    public void SharedJsonOptions_AreReadOnly()
    {
        Assert.True(GraphJsonOptions.Instance.IsReadOnly);
    }
}
