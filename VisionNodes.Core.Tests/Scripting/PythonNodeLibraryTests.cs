using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>The user's saved Python nodes: one file per node in their own folder.</summary>
public sealed class PythonNodeLibraryTests : IDisposable
{
    private const string Code = "limit: float = 0.5  # 0..1\n\ndef process(image):\n    return image > limit * 255\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-library", Guid.NewGuid().ToString("N"));

    private PythonNodeLibrary Library => new(_folder);

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    private static PythonNode Node(string title = "")
    {
        var node = new PythonNode { Title = title, Signature = "image: Image -> mask: Mask", Code = Code, TimeLimit = 42, Colors = ColorOrder.Rgb };
        node.SetVariable("limit", 0.25);
        return node;
    }

    [Fact]
    public void ASavedNode_IsReadBack_WithEverythingThatMakesIt()
    {
        PythonNode original = Node();
        Library.Save(SavedPythonNode.From(original, "Bright parts", "Pixels above the limit."));

        SavedPythonNode saved = Assert.Single(Library.LoadAll());
        PythonNode copy = saved.CreateNode();

        Assert.Equal("Bright parts", saved.Name);
        Assert.Equal("Pixels above the limit.", saved.Description);
        Assert.Equal("Bright parts", copy.Title); // the inserted node carries the saved name in its header
        Assert.Equal(original.Signature, copy.Signature);
        Assert.Equal(original.Code, copy.Code);
        Assert.Equal(0.25, copy.ValueOf(copy.Variables.Single()));
        Assert.Equal(42, copy.TimeLimit);
        Assert.Equal(ColorOrder.Rgb, copy.Colors);
        Assert.Equal(["mask.mask"], copy.Outputs.Select(p => p.Id)); // the ports come from the signature
    }

    [Fact]
    public void SavingUnderAnExistingName_IgnoringCase_ReplacesIt()
    {
        Library.Save(SavedPythonNode.From(Node(), "Edges", "old"));
        Library.Save(SavedPythonNode.From(Node(), "EDGES ", "new"));

        SavedPythonNode saved = Assert.Single(Library.LoadAll());
        Assert.Equal("EDGES", saved.Name); // trimmed, and the new spelling wins
        Assert.Equal("new", saved.Description);
        Assert.Single(Directory.GetFiles(_folder));
    }

    [Fact]
    public void Rename_KeepsTheContent_AndRefusesATakenName()
    {
        Library.Save(SavedPythonNode.From(Node(), "First", ""));
        Library.Save(SavedPythonNode.From(Node(), "Second", ""));

        Library.Rename("First", "Third");
        Assert.Throws<InvalidOperationException>(() => Library.Rename("Third", "second"));
        Assert.Throws<InvalidOperationException>(() => Library.Rename("Missing", "Fourth"));

        Assert.Equal(["Second", "Third"], Library.LoadAll().Select(n => n.Name));
        Assert.Equal(Code, Library.LoadAll().Single(n => n.Name == "Third").Code);
    }

    [Fact]
    public void Delete_RemovesOnlyThatNode()
    {
        Library.Save(SavedPythonNode.From(Node(), "Keep", ""));
        Library.Save(SavedPythonNode.From(Node(), "Drop", ""));

        Assert.True(Library.Delete("drop"));
        Assert.False(Library.Delete("drop"));

        Assert.Equal(["Keep"], Library.LoadAll().Select(n => n.Name));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void AnEmptyName_IsRefused(string name) =>
        Assert.Throws<ArgumentException>(() => Library.Save(SavedPythonNode.From(Node(), name, "")));

    [Fact]
    public void ATooLongName_IsRefused() =>
        Assert.Throws<ArgumentException>(() =>
            Library.Save(SavedPythonNode.From(Node(), new string('x', PythonNodeLibrary.MaxNameLength + 1), "")));

    [Fact]
    public void ANameWithCharactersNotAllowedInFileNames_StillSaves_UnderItsOwnName()
    {
        Library.Save(SavedPythonNode.From(Node(), "a/b: c*d?", ""));

        Assert.Equal("a/b: c*d?", Assert.Single(Library.LoadAll()).Name); // the name is inside the file
        Assert.All(Directory.GetFiles(_folder), f => Assert.StartsWith(_folder, Path.GetFullPath(f)));
    }

    [Fact]
    public void ABrokenFile_IsSkipped_WithAWarning()
    {
        Library.Save(SavedPythonNode.From(Node(), "Good", ""));
        File.WriteAllText(Path.Combine(_folder, "broken" + PythonNodeLibrary.Extension), "{ not json");
        var warnings = new List<string>();

        IReadOnlyList<SavedPythonNode> nodes = Library.LoadAll(warnings);

        Assert.Equal(["Good"], nodes.Select(n => n.Name));
        Assert.Contains(warnings, w => w.StartsWith("broken" + PythonNodeLibrary.Extension, StringComparison.Ordinal));
    }

    [Fact]
    public void AMissingFolder_IsAnEmptyLibrary() => Assert.Empty(Library.LoadAll());

    [Fact]
    public void TheNodesName_IsSavedWithTheProject_AndDoesNotRunTheCodeAgain()
    {
        var graph = new Graph();
        PythonNode node = graph.AddNode(Node());
        long version = node.Version;

        node.Title = "  Bright parts ";
        Assert.Equal("Bright parts", node.Title);
        Assert.Equal(version, node.Version); // only the header changed: the cached result stays valid

        var document = GraphSerializer.ToDocument(graph, NodeRegistry.CreateDefault(), projectDirectory: null);
        Graph loaded = GraphSerializer.FromDocument(document, NodeRegistry.CreateDefault(), projectDirectory: null).Graph;
        Assert.Equal("Bright parts", loaded.Nodes.OfType<PythonNode>().Single().Title);
    }
}
