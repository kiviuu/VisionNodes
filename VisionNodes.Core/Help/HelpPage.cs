using System.Collections.Concurrent;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;

namespace VisionNodes.Core.Help;

/// <summary>One block of a help page. The UI picks a look for each block TYPE (DataTemplates by type).</summary>
public abstract record HelpBlock;

/// <summary>"# Title" (level 1) or "## Section" (level 2).</summary>
public sealed record HelpHeading(int Level, string Text) : HelpBlock
{
    /// <summary>For the view: a binding can read a bool, but cannot compute "Level == 1" by itself.</summary>
    public bool IsTitle => Level == 1;
}

/// <summary>Running text; may contain **bold** and `code` (see <see cref="HelpPage.ParseInlines"/>).</summary>
public sealed record HelpParagraph(string Text) : HelpBlock;

/// <summary>"- item": one point of a list.</summary>
public sealed record HelpBullet(string Text) : HelpBlock;

/// <summary>A fenced block between ``` lines: formulas, kernels, pipelines - shown in a fixed-width font.</summary>
public sealed record HelpCode(string Text) : HelpBlock;

/// <summary>"- [text](https://...)" on a line of its own: a clickable link.</summary>
public sealed record HelpLink(string Text, Uri Uri) : HelpBlock;

/// <summary>The colour of a <see cref="HelpCallout"/>: what kind of remark it is.</summary>
public enum HelpCalloutKind
{
    /// <summary>Red: a risk - something that can break, lose data or harm (written "> [!CAUTION]" or "> [!DANGER]").</summary>
    Danger,

    /// <summary>Yellow: worth knowing before you rely on it (written "> [!WARNING]").</summary>
    Warning,

    /// <summary>Green: a tip, or what works well (written "> [!TIP]" or "> [!SUCCESS]").</summary>
    Success
}

/// <summary>
/// A coloured box around a paragraph - GitHub's "alert" syntax, so the .md file shows the same box on GitHub:
/// <code>
/// > [!WARNING]
/// > **Experimental.** May cause problems.
/// </code>
/// The text may contain **bold** and `code`, like a paragraph.
/// </summary>
public sealed record HelpCallout(HelpCalloutKind Kind, string Text) : HelpBlock
{
    // For the view: Classes.danger="{Binding IsDanger}" - a binding cannot compare an enum by itself.
    public bool IsDanger => Kind == HelpCalloutKind.Danger;

    public bool IsWarning => Kind == HelpCalloutKind.Warning;

    public bool IsSuccess => Kind == HelpCalloutKind.Success;
}

/// <summary>A piece of a line with one style: plain, **bold** or `code`.</summary>
public readonly record struct HelpSpan(string Text, bool Bold, bool Code);

/// <summary>
/// Help pages of the nodes: Markdown files (Help/&lt;node id&gt;.md) compiled into this assembly.
/// </summary>
/// <remarks>
/// <para>
/// Only a small, fixed subset of Markdown is understood - exactly what the pages use: headings (#, ##),
/// paragraphs, "-" lists, ``` code blocks, **bold**, `code`, links as list items of their own, and coloured
/// boxes in GitHub's alert syntax ("> [!WARNING]", see <see cref="HelpCallout"/>).
/// A full Markdown renderer would be a NuGet package; this subset is a few dozen lines, has no
/// dependency on the UI library version, and the same files read nicely on GitHub as documentation.
/// </para>
/// <para>
/// The parser lives in Core (not in the App): it is plain text processing, testable, and a command-line
/// tool could print the same help.
/// </para>
/// </remarks>
public static partial class HelpPage
{
    private const string ResourcePrefix = "VisionNodes.Help.";

    /// <summary>The page shown when no node is selected: basics of the editor.</summary>
    public const string OverviewId = "_overview";

    /// <summary>The risks of Python nodes and how they are isolated (opened from the Python settings too).</summary>
    public const string PythonSecurityId = "_python-security";

    /// <summary>Tools > Settings: what each limit does and how its range follows the computer.</summary>
    public const string SettingsId = "_settings";

    private static readonly ConcurrentDictionary<string, IReadOnlyList<HelpBlock>?> Cache = new();

    /// <summary>The parsed page of a node type (by its id, e.g. "edges.sobel"), or null when it has none.</summary>
    public static IReadOnlyList<HelpBlock>? Find(string pageId) =>
        // GetOrAdd: each page is read and parsed once, then served from memory (thread-safe).
        Cache.GetOrAdd(pageId, id => ReadResource(id) is { } text ? Parse(text) : null);

    private static string? ReadResource(string pageId)
    {
        using Stream? stream = typeof(HelpPage).Assembly.GetManifestResourceStream(ResourcePrefix + pageId + ".md");
        if (stream is null)
        {
            return null;
        }
        using var reader = new StreamReader(stream, Encoding.UTF8);
        return reader.ReadToEnd();
    }

    /// <summary>Splits Markdown text (the subset above) into blocks.</summary>
    public static IReadOnlyList<HelpBlock> Parse(string markdown)
    {
        var blocks = new List<HelpBlock>();
        var paragraph = new List<string>(); // lines of the paragraph being collected
        List<string>? code = null;          // not null while inside a ``` block
        HelpCalloutKind? callout = null;    // not null while inside a "> [!KIND]" box
        var calloutLines = new List<string>();

        foreach (string rawLine in markdown.ReplaceLineEndings("\n").Split('\n'))
        {
            string line = rawLine.TrimEnd();

            // A box goes on while its lines start with '>'; any other line (also an empty one) closes it.
            // Checked first, so that a "> ```" inside a box is the box's text, not the start of a code block.
            if (code is null && line.StartsWith('>'))
            {
                string content = line[1..].Trim();
                Match marker = CalloutMarker().Match(content);
                if (marker.Success && KindOf(marker.Groups["kind"].Value) is { } kind)
                {
                    FlushParagraph();
                    FlushCallout(); // two boxes in a row: the second marker starts a new one
                    callout = kind;
                }
                else if (callout is not null)
                {
                    if (content.Length > 0)
                    {
                        calloutLines.Add(content);
                    }
                }
                else
                {
                    // A plain quote (or an unknown [!KIND]): shown as ordinary text, not lost.
                    paragraph.Add(content);
                }
                continue;
            }
            FlushCallout();

            if (line.StartsWith("```", StringComparison.Ordinal))
            {
                if (code is null)
                {
                    FlushParagraph();
                    code = new List<string>();
                }
                else
                {
                    blocks.Add(new HelpCode(string.Join("\n", code)));
                    code = null;
                }
                continue;
            }
            if (code is not null)
            {
                code.Add(rawLine); // inside a code block everything is kept as it is, spaces included
                continue;
            }

            if (line.Length == 0)
            {
                FlushParagraph(); // an empty line ends a paragraph
            }
            else if (line.StartsWith("## ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new HelpHeading(2, line[3..].Trim()));
            }
            else if (line.StartsWith("# ", StringComparison.Ordinal))
            {
                FlushParagraph();
                blocks.Add(new HelpHeading(1, line[2..].Trim()));
            }
            else if (line.StartsWith("- ", StringComparison.Ordinal))
            {
                FlushParagraph();
                string item = line[2..].Trim();
                Match link = LinkPattern().Match(item);
                blocks.Add(link.Success && Uri.TryCreate(link.Groups["url"].Value, UriKind.Absolute, out Uri? uri)
                    ? new HelpLink(link.Groups["text"].Value, uri)
                    : new HelpBullet(item));
            }
            else
            {
                paragraph.Add(line.Trim());
            }
        }

        FlushParagraph();
        FlushCallout();
        if (code is not null)
        {
            blocks.Add(new HelpCode(string.Join("\n", code))); // unclosed ``` - keep the text anyway
        }
        return blocks;

        // Like a paragraph: the box's lines are joined with spaces. A marker with no text gives no box.
        void FlushCallout()
        {
            if (callout is { } kind && calloutLines.Count > 0)
            {
                blocks.Add(new HelpCallout(kind, string.Join(" ", calloutLines)));
            }
            callout = null;
            calloutLines.Clear();
        }

        // Lines of one paragraph are joined with spaces: line breaks in the file are only for editing.
        void FlushParagraph()
        {
            if (paragraph.Count > 0)
            {
                blocks.Add(new HelpParagraph(string.Join(" ", paragraph)));
                paragraph.Clear();
            }
        }
    }

    /// <summary>"Use **Otsu** on `Gray`" -> [plain "Use ", bold "Otsu", plain " on ", code "Gray"].</summary>
    public static IReadOnlyList<HelpSpan> ParseInlines(string text)
    {
        var spans = new List<HelpSpan>();
        int position = 0;
        foreach (Match match in InlinePattern().Matches(text))
        {
            if (match.Index > position)
            {
                spans.Add(new HelpSpan(text[position..match.Index], Bold: false, Code: false));
            }
            spans.Add(match.Groups["bold"].Success
                ? new HelpSpan(match.Groups["bold"].Value, Bold: true, Code: false)
                : new HelpSpan(match.Groups["code"].Value, Bold: false, Code: true));
            position = match.Index + match.Length;
        }
        if (position < text.Length)
        {
            spans.Add(new HelpSpan(text[position..], Bold: false, Code: false));
        }
        return spans;
    }

    /// <summary>
    /// The kind a "[!KIND]" marker names, or null for one this parser does not colour (GitHub's NOTE, IMPORTANT).
    /// GitHub's own names first, so the file looks the same there; DANGER and SUCCESS are accepted as other words.
    /// </summary>
    private static HelpCalloutKind? KindOf(string marker) => marker.ToUpperInvariant() switch
    {
        "CAUTION" or "DANGER" => HelpCalloutKind.Danger,
        "WARNING" => HelpCalloutKind.Warning,
        "TIP" or "SUCCESS" => HelpCalloutKind.Success,
        _ => null
    };

    // "[!WARNING]" alone on the first line of a box (the text follows on the next "> " lines, as on GitHub).
    [GeneratedRegex(@"^\[!(?<kind>[A-Za-z]+)\]$")]
    private static partial Regex CalloutMarker();

    // [GeneratedRegex]: the regular expression is compiled to C# at BUILD time by a source generator
    // (faster start, errors in the pattern found by the compiler). The method body is generated.
    [GeneratedRegex(@"^\[(?<text>[^\]]+)\]\((?<url>[^)\s]+)\)$")]
    private static partial Regex LinkPattern();

    // **bold** or `code`; the shortest match (+?) so "**a** and **b**" gives two bold spans.
    [GeneratedRegex(@"\*\*(?<bold>.+?)\*\*|`(?<code>[^`]+)`")]
    private static partial Regex InlinePattern();
}
