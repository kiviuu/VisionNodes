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
