using VisionNodes.Core.Help;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Help;

public class HelpPageTests
{
    // ---- contract tests: a new node or enum value without help fails here, with its name ----

    public static TheoryData<string> NodeIds()
    {
        var data = new TheoryData<string>();
        foreach (NodeDescriptor node in NodeRegistry.CreateDefault().Nodes)
        {
            data.Add(node.TypeId);
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(NodeIds))]
    public void EveryNode_HasAHelpPage_TitledWithItsName(string typeId)
    {
        NodeDescriptor node = NodeRegistry.CreateDefault().Find(typeId)!;

        IReadOnlyList<HelpBlock>? page = HelpPage.Find(typeId);

        Assert.True(page is not null, $"Missing VisionNodes.Core/Help/{typeId}.md");
        Assert.Equal(new HelpHeading(1, node.DisplayName), page[0]); // the same name as in the palette
        Assert.Contains(page, block => block is HelpParagraph);
    }

    [Fact]
    public void OverviewPageExists()
    {
        Assert.NotNull(HelpPage.Find(HelpPage.OverviewId));
    }

    [Fact]
    public void PythonSecurityPageExists_AndSaysTheIsolationIsNotPerfect()
    {
        IReadOnlyList<HelpBlock>? page = HelpPage.Find(HelpPage.PythonSecurityId);

        Assert.NotNull(page);
        Assert.Equal(new HelpHeading(1, "Python nodes: security and risks"), page[0]);
        Assert.Contains(page, block => block is HelpHeading { Text: "What is not protected" });
    }

    [Fact]
    public void UnknownPage_IsNull()
    {
        Assert.Null(HelpPage.Find("no.such-node"));
    }

    /// <summary>Plain colours explain themselves; every other choice must say what it does.</summary>
    private static readonly HashSet<object> SelfExplanatory =
    [
        OverlayColor.Red, OverlayColor.Green, OverlayColor.Blue, OverlayColor.Yellow, OverlayColor.White,
        MaskBackground.Black, MaskBackground.White
    ];

    [Fact]
    public void EveryChoiceOfEveryParameter_HasADescription()
    {
        IEnumerable<string> missing = NodeRegistry.CreateDefault().Nodes
            .SelectMany(node => node.Parameters)
            .SelectMany(parameter => parameter.Choices)
            .Where(choice => choice.Description is null && !SelfExplanatory.Contains(choice.Value))
            .Select(choice => $"{choice.Value.GetType().Name}.{choice.Name}")
            .Distinct();

        Assert.Empty(missing);
    }

    // ---- the Markdown subset ----

    [Fact]
    public void Parse_RecognisesEveryBlock()
    {
        const string markdown = """
            # Title
            First line
            second line.

            ## Section
            - item one
            - [OpenCV](https://docs.opencv.org/4.x/)
            ```
             0 -1
            -1  5
            ```
            """;

        Assert.Equal(
            [
                new HelpHeading(1, "Title"),
                new HelpParagraph("First line second line."), // lines of a paragraph are joined
                new HelpHeading(2, "Section"),
                new HelpBullet("item one"),
                new HelpLink("OpenCV", new Uri("https://docs.opencv.org/4.x/")),
                new HelpCode(" 0 -1\n-1  5") // spaces inside code blocks are kept
            ],
            HelpPage.Parse(markdown));
    }

    [Fact]
    public void Parse_Callouts_OfEveryKind_JoinTheirLines()
    {
        const string markdown = """
            > [!CAUTION]
            > Can **lose** data
            > on a crash.

            > [!WARNING]
            > Slow.
            > [!TIP]
            > Use `Otsu`.
            """;

        Assert.Equal(
            [
                new HelpCallout(HelpCalloutKind.Danger, "Can **lose** data on a crash."), // markup stays for the view
                new HelpCallout(HelpCalloutKind.Warning, "Slow."),
                new HelpCallout(HelpCalloutKind.Success, "Use `Otsu`.") // a new marker starts a new box
            ],
            HelpPage.Parse(markdown));
    }

    [Theory]
    [InlineData("DANGER", HelpCalloutKind.Danger)]
    [InlineData("success", HelpCalloutKind.Success)] // the marker's case does not matter
    public void Parse_Callout_AcceptsTheOtherNames(string marker, HelpCalloutKind kind)
    {
        Assert.Equal([new HelpCallout(kind, "Text.")], HelpPage.Parse($"> [!{marker}]\n> Text."));
    }

    [Fact]
    public void Parse_Callout_EndsAtTheFirstLineWithoutAQuoteMark()
    {
        Assert.Equal(
            [new HelpCallout(HelpCalloutKind.Warning, "Inside."), new HelpParagraph("Outside.")],
            HelpPage.Parse("> [!WARNING]\n> Inside.\nOutside."));
    }

    [Fact]
    public void Parse_PlainQuoteOrUnknownMarker_IsKeptAsText()
    {
        // Nothing is lost: an unknown kind (GitHub's NOTE) shows up as text - and the contract test below finds it.
        Assert.Equal([new HelpParagraph("Just a quote.")], HelpPage.Parse("> Just a quote."));
        Assert.Equal([new HelpParagraph("[!NOTE] Text.")], HelpPage.Parse("> [!NOTE]\n> Text."));
    }

    [Theory]
    [MemberData(nameof(NodeIds))]
    public void NoPage_HasAnUnknownCalloutMarker(string typeId)
    {
        IEnumerable<string> texts = HelpPage.Find(typeId)!.OfType<HelpParagraph>().Select(p => p.Text);

        Assert.DoesNotContain(texts, text => text.Contains("[!", StringComparison.Ordinal));
    }

    [Theory]
    [MemberData(nameof(NodeIds))]
    public void AnExperimentalNode_SaysSo_RightUnderItsTitle(string typeId)
    {
        NodeDescriptor node = NodeRegistry.CreateDefault().Find(typeId)!;
        IReadOnlyList<HelpBlock> page = HelpPage.Find(typeId)!;

        // The other way round too: a page must not call a node experimental when the editor does not mark it.
        bool saysExperimental = page.Count > 1 && page[1] is HelpCallout { Kind: not HelpCalloutKind.Success } callout
                                && callout.Text.StartsWith("**Experimental.**", StringComparison.Ordinal);
        Assert.Equal(node.IsExperimental, saysExperimental);
    }

    [Fact]
    public void ThePythonNode_IsExperimental()
    {
        Assert.True(NodeRegistry.CreateDefault().Find("script.python")!.IsExperimental);
    }

    [Fact]
    public void OnlyThePythonNode_DeclaresItsOwnPorts()
    {
        // Its help then says the ports are not fixed instead of listing a new node's defaults as if they were.
        Assert.Equal(["script.python"],
            NodeRegistry.CreateDefault().Nodes.Where(d => d.HasConfigurablePorts).Select(d => d.TypeId));
    }

    [Fact]
    public void ParseInlines_BoldAndCode()
    {
        Assert.Equal(
            [
                new HelpSpan("Use ", false, false),
                new HelpSpan("Otsu", true, false),
                new HelpSpan(" on ", false, false),
                new HelpSpan("Gray", false, true),
                new HelpSpan(" and ", false, false),
                new HelpSpan("Canny", true, false)
            ],
            HelpPage.ParseInlines("Use **Otsu** on `Gray` and **Canny**"));
    }

    [Fact]
    public void ParseInlines_PlainText_IsOneSpan()
    {
        Assert.Equal([new HelpSpan("no markup", false, false)], HelpPage.ParseInlines("no markup"));
    }
}
