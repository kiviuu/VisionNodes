using System;
using System.Windows.Input;
using Avalonia;
using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using VisionNodes.Core.Serialization;

namespace VisionNodes.App.ViewModels.Editor;

/// <summary>Colours of frames - a few clearly different ones, matching the port colours.</summary>
public enum FrameColor
{
    Gray,
    Blue,
    Green,
    Yellow,
    Red,
    Purple,
    // Added later - at the END, so nothing else changes (projects store the colour by name anyway).
    Orange
}

/// <summary>
/// A frame on the canvas: a coloured rectangle with a title and an optional comment, drawn BEHIND the
/// nodes. Dragging its header moves the nodes inside it too (Nodify's GroupingNode does that).
/// </summary>
/// <remarks>
/// Pure editor data: the Core graph knows nothing about frames. They are saved in the project file
/// (GraphDocument.Frames) and take part in undo/redo, because the history stores whole documents.
/// Not sealed: a <see cref="CommentViewModel"/> is a frame too, so it is saved, copied, deleted and undone the same way.
/// </remarks>
public partial class FrameViewModel : CanvasItemViewModel
{
    public FrameViewModel(Guid id, ICommand resizedCommand)
    {
        Id = id;
        ResizedCommand = resizedCommand;
    }

    public Guid Id { get; }

    /// <summary>The editor's "a resize has finished" command: one undo step per resize.</summary>
    public ICommand ResizedCommand { get; }

    [ObservableProperty]
    public partial string Title { get; set; } = "Frame";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasText))]
    public partial string Text { get; set; } = "";

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HeaderBrush), nameof(BodyBrush))]
    public partial FrameColor Color { get; set; } = FrameColor.Gray;

    /// <summary>
    /// Size of the WHOLE frame, title bar included. Two-way with GroupingNode.ActualSize: the user resizes
    /// the frame with the corner thumb.
    /// </summary>
    [ObservableProperty]
    public partial Size Size { get; set; } = new(360, 240);

    public bool HasText => !string.IsNullOrWhiteSpace(Text);

    /// <summary>
    /// Is the point (a node's top-left corner) inside the frame? The same rule Nodify uses to decide what
    /// moves with a frame is not available to us; the corner is a good, predictable stand-in.
    /// </summary>
    public virtual bool Contains(Point point) => new Rect(Location, Size).Contains(point);

    /// <summary>Frames lie under the nodes (NodeViewModel uses 1).</summary>
    public override int ZIndex => 0;

    // The same colour twice: a stronger header and a faint body, so the nodes on top stay readable.
    public virtual IBrush HeaderBrush => new SolidColorBrush(BaseColor(Color), 0.55);

    public virtual IBrush BodyBrush => new SolidColorBrush(BaseColor(Color), 0.12);

    private static Color BaseColor(FrameColor color) => color switch
    {
        FrameColor.Blue => Avalonia.Media.Color.Parse("#4FA3E0"),
        FrameColor.Green => Avalonia.Media.Color.Parse("#7CC67C"),
        FrameColor.Yellow => Avalonia.Media.Color.Parse("#F0C04A"),
        FrameColor.Red => Avalonia.Media.Color.Parse("#E06C75"),
        FrameColor.Purple => Avalonia.Media.Color.Parse("#C678DD"),
        FrameColor.Orange => Avalonia.Media.Color.Parse("#FF8C1A"), // vivid: frames of inserted templates
        _ => Avalonia.Media.Color.Parse("#808080")
    };

    public virtual FrameDocument ToDocument() => new()
    {
        Id = Id,
        Title = Title,
        Text = Text,
        Color = Color.ToString(),
        X = Location.X,
        Y = Location.Y,
        Width = Size.Width,
        Height = Size.Height
    };

    /// <summary>A frame - or a comment, when the document has a kind.</summary>
    public static FrameViewModel FromDocument(FrameDocument document, ICommand resizedCommand) =>
        document.Kind is not null ? CommentViewModel.FromCommentDocument(document, resizedCommand) : FrameFromDocument(document, resizedCommand);

    private static FrameViewModel FrameFromDocument(FrameDocument document, ICommand resizedCommand) =>
        new(document.Id, resizedCommand)
        {
            Title = document.Title ?? "",
            Text = document.Text ?? "",
            // An unknown name (a newer version, a typo in a hand-edited file) falls back to gray.
            Color = Enum.TryParse(document.Color, out FrameColor color) ? color : FrameColor.Gray,
            Location = new Point(document.X, document.Y),
            Size = new Size(document.Width, document.Height)
        };
}
