using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Scripting;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>Packs of saved Python nodes (*.vnnodes): export, import, name conflicts, and files that are not packs.</summary>
public sealed class PythonNodePackTests : IDisposable
{
    private const string Code = "def process(image):\n    return image\n";

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-packs", Guid.NewGuid().ToString("N"));

    public PythonNodePackTests() => Directory.CreateDirectory(_folder);

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private string File(string name) => Path.Combine(_folder, name);

    private static SavedPythonNode Saved(string name, string code = Code) =>
        new(name, $"{name} does things.", "image: Image -> result: Image", code, "{\"limit\":0.5}", ColorOrder.Rgb, 30);

    [Fact]
    public void APack_IsReadBack_NodeForNode()
    {
        SavedPythonNode[] nodes = [Saved("Edges"), Saved("Blobs", Code + "# other\n")];
        PythonNodePack.Write(File("mine.vnnodes"), nodes);

        PythonNodePackContent read = PythonNodePack.Read(File("mine.vnnodes"));

        Assert.Equal(nodes, read.Nodes); // records: every field equal
        Assert.Empty(read.Warnings);
    }

    [Fact]
    public void BrokenNodes_AreLeftOut_WithAReason_TheRestComesIn()
    {
        System.IO.File.WriteAllText(File("mixed.vnnodes"), """
            {
              "kind": "VisionNodes Python nodes",
              "formatVersion": 1,
              "nodes": [
                { "formatVersion": 1, "name": "Good", "signature": "image: Image -> result: Image", "code": "x", "colors": "Rgb", "timeLimit": 9999 },
                { "formatVersion": 1, "name": "No arrow", "signature": "image: Image", "code": "x", "colors": "Rgb", "timeLimit": 30 },
                { "formatVersion": 1, "name": "", "signature": "a: Image -> b: Image", "code": "x", "colors": "Rgb", "timeLimit": 30 },
                { "formatVersion": 1, "name": "good", "signature": "a: Image -> b: Image", "code": "y", "colors": "Rgb", "timeLimit": 30 },
                null
              ]
            }
            """);

        PythonNodePackContent read = PythonNodePack.Read(File("mixed.vnnodes"));

        SavedPythonNode good = Assert.Single(read.Nodes);
        Assert.Equal("Good", good.Name);
        Assert.Equal(600, good.TimeLimit); // clamped like a saved node
        Assert.Equal(4, read.Warnings.Count);
        Assert.Contains(read.Warnings, w => w.Contains("->"));          // the signature's own message
        Assert.Contains(read.Warnings, w => w.Contains("no name"));
        Assert.Contains(read.Warnings, w => w.Contains("'good'"));      // the same name, ignoring case
        Assert.Contains(read.Warnings, w => w.Contains("Node 5"));      // null
        Assert.DoesNotContain(read.Warnings, w => w.EndsWith("..", StringComparison.Ordinal)); // seen in the app once
    }

    [Theory]
    [InlineData("""{ "formatVersion": 1, "nodes": [] }""", "Not a pack")]                                        // no marker: e.g. a project
    [InlineData("""{ "kind": "VisionNodes Python nodes", "formatVersion": 99, "nodes": [] }""", "newer version")]
    [InlineData("""{ "kind": "VisionNodes Python nodes", "formatVersion": 1, "nodes": [] }""", "no Python node")]
    [InlineData("not json at all", "Not a pack")]
    public void NotAPack_IsRefused_InWords(string content, string expected)
    {
        System.IO.File.WriteAllText(File("bad.vnnodes"), content);

        var error = Assert.Throws<InvalidDataException>(() => PythonNodePack.Read(File("bad.vnnodes")));
        Assert.Contains(expected, error.Message);
    }

    [Fact]
    public void ATooBigFile_IsNotEvenParsed()
    {
        using (FileStream stream = System.IO.File.Create(File("huge.vnnodes")))
        {
            stream.SetLength(PythonNodePack.MaxFileBytes + 1);
        }
        var error = Assert.Throws<InvalidDataException>(() => PythonNodePack.Read(File("huge.vnnodes")));
        Assert.Contains("larger than", error.Message);
    }

    [Fact]
    public void Import_NameConflicts_Replace_KeepBoth_Skip()
    {
        var library = new PythonNodeLibrary(Path.Combine(_folder, "library"));
        library.Save(Saved("Edges", "old"));

        Assert.Null(library.Import(Saved("Edges", "skipped"), ImportChoice.Skip));
        Assert.Equal("EDGES (2)", library.Import(Saved("EDGES", "both"), ImportChoice.KeepBoth)); // its own spelling
        Assert.Equal("Edges (3)", library.Import(Saved("Edges", "both again"), ImportChoice.KeepBoth));
        Assert.Equal("Blobs", library.Import(Saved("Blobs"), ImportChoice.Skip)); // no conflict: always imported
        Assert.Equal("Edges", library.Import(Saved("Edges", "replaced"), ImportChoice.Replace));

        Dictionary<string, string> codes = library.LoadAll().ToDictionary(n => n.Name, n => n.Code);
        Assert.Equal(new Dictionary<string, string>
        {
            ["Blobs"] = Code, ["Edges"] = "replaced", ["EDGES (2)"] = "both", ["Edges (3)"] = "both again"
        }, codes);
    }

    [Fact]
    public void KeepBoth_OnALongName_StaysWithinTheLimit()
    {
        var library = new PythonNodeLibrary(Path.Combine(_folder, "library"));
        string longName = new('x', PythonNodeLibrary.MaxNameLength);
        library.Save(Saved(longName));

        string? name = library.Import(Saved(longName), ImportChoice.KeepBoth);

        Assert.NotNull(name);
        Assert.True(name.Length <= PythonNodeLibrary.MaxNameLength, name);
        Assert.EndsWith(" (2)", name);
    }

    [Fact]
    public void Writing_NoNodes_IsRefused() =>
        Assert.Throws<ArgumentException>(() => PythonNodePack.Write(File("empty.vnnodes"), []));
}
