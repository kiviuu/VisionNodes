using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;
using VisionNodes.Core.Templates;

namespace VisionNodes.Core.Tests.Templates;

public sealed class TemplatesTests : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    // A fresh, empty folder per test class instance (xUnit creates one instance per test).
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "vn-templates-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    /// <summary>Load image (with a file) -> Gaussian blur (sigma 3) -> Output, at some canvas positions.</summary>
    private static (GraphDocument Project, Guid Load, Guid Blur, Guid Output) Project()
    {
        var graph = new Graph();
        var load = graph.AddNode(new LoadImageNode { FilePath = Path.Combine(Path.GetTempPath(), "photo.png") });
        var blur = graph.AddNode(new GaussianBlurNode { Sigma = 3 });
        var output = graph.AddNode(new OutputNode());
        graph.Connect(load.Id, LoadImageNode.OutputPort, blur.Id, GaussianBlurNode.InputPort);
        graph.Connect(blur.Id, GaussianBlurNode.OutputPort, output.Id, OutputNode.InputPort);
        var positions = new Dictionary<Guid, NodePosition>
        {
            [load.Id] = new(300, 200), [blur.Id] = new(560, 240), [output.Id] = new(820, 200)
        };
        return (GraphSerializer.ToDocument(graph, Registry, projectDirectory: null, positions), load.Id, blur.Id, output.Id);
    }

    /// <summary>A template of the whole <see cref="Project"/> (ONE project: its ids must match the selection).</summary>
    private static PipelineTemplate Template(string name, string description = "")
    {
        GraphDocument project = Project().Project;
        return TemplateFactory.Create(name, description, project, project.Nodes.Select(n => n.Id).ToHashSet(), Registry);
    }

    // ---- TemplateFactory ----

    [Fact]
    public void Create_KeepsParametersAndWires_DropsFilesAndTheOutput()
    {
        (GraphDocument project, Guid load, Guid blur, Guid output) = Project();

        PipelineTemplate template = TemplateFactory.Create(" Blur it ", "desc", project, new HashSet<Guid> { load, blur, output }, Registry);

        Assert.Equal("Blur it", template.Name); // trimmed
        Assert.Equal(2, template.NodeCount);    // no Output
        Assert.Single(template.Graph.Connections); // load -> blur; the wire to Output is gone with it
        Assert.DoesNotContain(template.Graph.Nodes, n => n.Id == load || n.Id == blur); // fresh ids

        // Loading it back: the blur kept its sigma, the Load image node has no file.
        GraphLoadResult loaded = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null);
        Assert.Empty(loaded.Warnings);
        Assert.Null(loaded.Graph.Nodes.OfType<LoadImageNode>().Single().FilePath);
        Assert.Equal(3, loaded.Graph.Nodes.OfType<GaussianBlurNode>().Single().Sigma);
    }

    [Fact]
    public void Create_MovesTheTopLeftNodeToTheOrigin()
    {
        PipelineTemplate template = Template("Blur it");

        Assert.Equal((0.0, 0.0), GraphFragments.TopLeft(template.Graph));
        Assert.Contains(template.Graph.Nodes, n => n is { X: 260, Y: 40 }); // the blur, relative to the load node
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Create_RejectsAnEmptyName(string name)
    {
        (GraphDocument project, Guid load, _, _) = Project();
        Assert.Throws<ArgumentException>(() => TemplateFactory.Create(name, "", project, new HashSet<Guid> { load }, Registry));
    }

    [Fact]
    public void Create_RejectsASelectionWithOnlyTheOutput()
    {
        (GraphDocument project, _, _, Guid output) = Project();
        Assert.Throws<ArgumentException>(() => TemplateFactory.Create("Out", "", project, new HashSet<Guid> { output }, Registry));
    }

    // ---- UserTemplateStore ----

    [Fact]
    public void Store_SavesAndLoads_SortedByName()
    {
        var store = new UserTemplateStore(_folder);
        Assert.Empty(store.LoadAll()); // the folder does not even exist yet

        store.Save(Template("Zeta", "last"));
        store.Save(Template("alpha", "first"));

        IReadOnlyList<PipelineTemplate> all = store.LoadAll();
        Assert.Equal(["alpha", "Zeta"], all.Select(t => t.Name));
        Assert.Equal("first", all[0].Description);
        Assert.Equal(2, all[0].NodeCount);
        Assert.False(all[0].IsBuiltIn);
    }

    [Fact]
    public void Store_SavingTheSameName_ReplacesIt_IgnoringCase()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Blur", "old"));

        store.Save(Template("BLUR", "new"));

        PipelineTemplate only = Assert.Single(store.LoadAll());
        Assert.Equal(("BLUR", "new"), (only.Name, only.Description));
        Assert.Single(Directory.GetFiles(_folder)); // overwritten, not a second file
    }

    [Fact]
    public void Store_Rename_MovesTheTemplate_AndRefusesATakenName()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("First"));
        store.Save(Template("Second"));

        store.Rename("First", "Renamed");
        Assert.Equal(["Renamed", "Second"], store.LoadAll().Select(t => t.Name));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);

        Assert.Throws<InvalidOperationException>(() => store.Rename("Renamed", "second")); // taken (case ignored)
        store.Rename("Second", "SECOND"); // only the case: allowed, still one file
        Assert.Equal(["Renamed", "SECOND"], store.LoadAll().Select(t => t.Name));
        Assert.Equal(2, Directory.GetFiles(_folder).Length);
    }

    [Fact]
    public void Store_Delete_RemovesTheFile()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Gone"));

        Assert.True(store.Delete("gone"));
        Assert.False(store.Delete("gone"));
        Assert.Empty(store.LoadAll());
    }

    [Fact]
    public void Store_NamesThatAreBadFileNames_StillGetTheirOwnFiles()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("in/out"));
        store.Save(Template("in_out")); // the same "safe" file name -> a second, numbered file

        Assert.Equal(["in/out", "in_out"], store.LoadAll().Select(t => t.Name));
    }

    [Fact]
    public void Store_SkipsABrokenFile_WithAWarning()
    {
        var store = new UserTemplateStore(_folder);
        store.Save(Template("Good"));
        File.WriteAllText(Path.Combine(_folder, "broken" + UserTemplateStore.Extension), "{ not json");

        var warnings = new List<string>();
        Assert.Equal(["Good"], store.LoadAll(warnings).Select(t => t.Name));
        Assert.Contains(warnings, w => w.StartsWith("broken"));
    }

    // ---- built-in templates ----

    [Fact]
    public void BuiltIns_HaveUniqueNames_AndLoadWithoutWarnings()
    {
        IReadOnlyList<PipelineTemplate> builtIns = BuiltInTemplates.Create(Registry);

        Assert.Equal(builtIns.Count, builtIns.Select(t => t.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        foreach (PipelineTemplate template in builtIns)
        {
            Assert.True(template.IsBuiltIn);
            Assert.True(template.NodeCount > 0 && template.Width > 0 && template.Height > 0, template.Name);
            GraphLoadResult loaded = GraphSerializer.FromDocument(template.Graph, Registry, projectDirectory: null);
            Assert.Empty(loaded.Warnings);
            // Every wire of the template is in the loaded graph: none was rejected.
            Assert.Equal(template.Graph.Connections.Count, loaded.Graph.Connections.Count);
            Assert.DoesNotContain(loaded.Graph.Nodes, n => n is OutputNode);
        }
    }
}
