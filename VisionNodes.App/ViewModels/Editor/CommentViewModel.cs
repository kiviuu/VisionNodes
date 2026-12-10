using System;
using System.ComponentModel;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>What a comment is about: its colour and icon.</summary>
/// <remarks>Saved by NAME, so new kinds can be added anywhere in the list.</remarks>
public enum CommentKind
{
    [Description("A note, an explanation")]
    Info,

    [Description("Something still to do")]
    Todo,

    [Description("Watch out: it may not work as expected")]
    Warning,

    [Description("Must not be missed")]
    Important,

    [Description("Checked: it works")]
    Success,

    [Description("Known to be wrong")]
    Wrong
}

/// <summary>
/// A comment on the canvas: a note with a kind, a title and a text, in the kind's colour - square, so it does not look
/// like a node. Unlike its base, a frame, it holds no nodes: it is moved like a node and moves nothing else.
/// </summary>
/// <remarks>
/// A frame in the project file (FrameDocument with a Kind): that way comments are saved - inside groups too -, copied,
/// pasted, deleted, undone and put into templates exactly like frames, with no code of their own for any of it.
/// Never evaluated, never batch-run, never exported: the graph does not know them.
/// </remarks>
public sealed partial class CommentViewModel : FrameViewModel
{
    /// <summary>The width of a comment; the height follows the text.</summary>
    public const double DefaultWidth = 240;

    public CommentViewModel(Guid id, ICommand resizedCommand, DateTimeOffset created) : base(id, resizedCommand)
    {
        Created = created;
        Title = "Comment";
        // A frame needs a size in the file (it is checked when loading); a comment's height comes from its text.
        Size = new Size(DefaultWidth, 80);
    }

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderBrush), nameof(BodyBrush), nameof(Icon), nameof(CreatedText))]
    public partial CommentKind Kind { get; set; } = CommentKind.Info;

    /// <summary>When the comment was added - kept through copies, undo and saving.</summary>
    public DateTimeOffset Created { get; }

    /// <summary>The tooltip: "Added 10.12.2026 18:42" in the computer's time zone and date format.</summary>
    public string CreatedText => $"{Kind}, added {Created.ToLocalTime():g}";

    public string Icon => IconOf(Kind);

    /// <summary>The kind's symbol - on the comment and in the dialog's list.</summary>
    public static string IconOf(CommentKind kind) => kind switch
    {
        CommentKind.Todo => "\u2610",      // ballot box
        CommentKind.Warning => "\u26A0",   // warning sign
        CommentKind.Important => "!",
        CommentKind.Success => "\u2713",   // check mark
        CommentKind.Wrong => "\u2717",     // ballot x
        _ => "\u24D8"                      // circled i
    };

    // The whole comment in its kind's colour: a strong header, a light body - the text stays readable on both themes.
    public override IBrush HeaderBrush => new SolidColorBrush(BaseColor(Kind));

    public override IBrush BodyBrush => new SolidColorBrush(BaseColor(Kind), 0.28);

    /// <summary>
    /// A comment holds no nodes: copying, cutting or arranging it never takes the nodes under it along (the frame's
    /// rule - "what lies inside" - asks this).
    /// </summary>
    public override bool Contains(Point point) => false;

    /// <summary>Comments lie on the frames, under the nodes - like frames they keep their place in the list.</summary>
    public override int ZIndex => 0;

    private static Avalonia.Media.Color BaseColor(CommentKind kind) => kind switch
    {
        CommentKind.Todo => Avalonia.Media.Color.Parse("#9B59D0"),
        CommentKind.Warning => Avalonia.Media.Color.Parse("#D93F3F"),
        CommentKind.Important => Avalonia.Media.Color.Parse("#E67E22"),
        CommentKind.Success => Avalonia.Media.Color.Parse("#2E9E4F"),
        CommentKind.Wrong => Avalonia.Media.Color.Parse("#8E1B2C"),
        _ => Avalonia.Media.Color.Parse("#2F7FD0")
    };

    public override FrameDocument ToDocument() => base.ToDocument() with
    {
        Color = "",
        Kind = Kind.ToString(),
        Created = Created.ToUniversalTime()
    };

    public static CommentViewModel FromCommentDocument(FrameDocument document, ICommand resizedCommand) =>
        new(document.Id, resizedCommand, document.Created ?? DateTimeOffset.UtcNow)
        {
            Title = document.Title ?? "",
            Text = document.Text ?? "",
            // An unknown name (a newer version, a hand-edited file) is shown as Info.
            Kind = Enum.TryParse(document.Kind, out CommentKind kind) ? kind : CommentKind.Info,
            Location = new Point(document.X, document.Y),
            Size = new Size(document.Width > 0 ? document.Width : DefaultWidth, document.Height > 0 ? document.Height : 80)
        };
}
