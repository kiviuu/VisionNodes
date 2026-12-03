using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Registry;

public class NodeSearchTests
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    private static List<string> Search(string query) =>
        NodeSearch.Rank(Registry.Nodes, query).Select(d => d.TypeId).ToList();

    [Fact]
    public void EmptyQuery_ReturnsEverything_InTheOriginalOrder()
    {
        Assert.Equal(Registry.Nodes.Select(d => d.TypeId), Search("   "));
    }

    [Fact]
    public void StartOfTheName_ComesFirst()
    {
        Assert.Equal("filter.gaussian-blur", Search("gaus")[0]);
    }

    [Fact]
    public void Search_IgnoresCase()
    {
        Assert.Equal(Search("median"), Search("MEDIAN"));
    }

    [Fact]
    public void EveryWord_HasToMatch()
    {
        List<string> found = Search("blur med");
        Assert.Contains("filter.median", found);
        Assert.DoesNotContain("filter.gaussian-blur", found);
    }

    [Theory]
    [InlineData("cc", "segmentation.connected-components")]
    [InlineData("nlm", "noise.denoise-nlm")]
    public void Initials_FindTheNode(string query, string expected)
    {
        Assert.Equal(expected, Search(query)[0]);
    }

    [Fact]
    public void NameMatches_RankAboveCategoryMatches()
    {
        // "Morphology" is both a node name and a category: the node itself is the best hit, the rest of
        // the category follows.
        List<string> found = Search("morph");
        Assert.Equal("morphology.basic", found[0]);
        Assert.Contains("morphology.fill-holes", found);
    }

    [Fact]
    public void NoMatch_GivesAnEmptyList()
    {
        Assert.Empty(Search("zzzz-not-a-node"));
    }

    // ---- entries that are not node types: the user's saved Python nodes (one type, many names) ----

    private static readonly SearchEntry[] Saved =
    [
        new("Split touching cells", "Scripting My Python nodes", "script.python", "Watershed on the distance transform."),
        new("Bright parts", "Scripting My Python nodes", "script.python", "Pixels above a limit.")
    ];

    [Fact]
    public void Entries_AreFoundByTheirOwnName_AndInitials()
    {
        Assert.Equal("Split touching cells", NodeSearch.Rank(Saved, e => e, "split")[0].Name);
        Assert.Equal("Split touching cells", NodeSearch.Rank(Saved, e => e, "stc")[0].Name);
        Assert.Equal("Bright parts", NodeSearch.Rank(Saved, e => e, "limit").Single().Name); // its description
    }

    [Fact]
    public void Entries_ShareTheirTypeAndCategory_SoOneWordListsThemAll()
    {
        Assert.Equal(2, NodeSearch.Rank(Saved, e => e, "my python").Count);
    }

    [Fact]
    public void ANodeType_ScoresTheSame_AsItsEntry()
    {
        NodeDescriptor blur = Registry.Find("filter.gaussian-blur")!;
        string[] words = NodeSearch.Words("gaus blur");

        Assert.Equal(NodeSearch.Score(blur, words), NodeSearch.Score(SearchEntry.Of(blur), words));
    }
}

public class PortMatchingTests
{
    [Fact]
    public void Mask_GoesToTheMaskInput_BeforeTheMoreGeneralImageInput()
    {
        var node = new ApplyMaskNode();

        IReadOnlyList<PortDefinition> inputs = PortMatching.InputsAccepting(node, PortType.BinaryMask);

        Assert.Equal([ApplyMaskNode.MaskPort, ApplyMaskNode.ImagePort], inputs.Select(p => p.Id));
    }

    [Fact]
    public void ColourImage_FitsOnlyTheImageInput()
    {
        IReadOnlyList<PortDefinition> inputs = PortMatching.InputsAccepting(new ApplyMaskNode(), PortType.Image);

        Assert.Equal([ApplyMaskNode.ImagePort], inputs.Select(p => p.Id));
    }

    [Fact]
    public void NoInputAccepts_IncompatibleData()
    {
        // Connected components wants a mask; a label map cannot go there.
        Assert.Empty(PortMatching.InputsAccepting(new ConnectedComponentsNode(), PortType.Labels));
    }

    [Fact]
    public void Outputs_FeedingAnInput_UseTheirUnconnectedType()
    {
        // Gaussian blur, unconnected, gives a gray image: fine for an Image input, not for a mask input.
        Assert.Single(PortMatching.OutputsFeeding(new GaussianBlurNode(), PortType.Image));
        Assert.Empty(PortMatching.OutputsFeeding(new GaussianBlurNode(), PortType.BinaryMask));
    }

    [Fact]
    public void Outputs_ExactTypeFirst()
    {
        // Connected components: Labels and Number outputs - a Number input takes only the count.
        IReadOnlyList<PortDefinition> outputs = PortMatching.OutputsFeeding(new ConnectedComponentsNode(), PortType.Number);

        Assert.Equal([ConnectedComponentsNode.CountPort], outputs.Select(p => p.Id));
    }
}
