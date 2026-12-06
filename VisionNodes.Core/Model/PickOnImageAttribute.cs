namespace VisionNodes.Core.Model;

/// <summary>What the user marks on the image to set a <see cref="PickOnImageAttribute"/>.</summary>
public enum PickShape
{
    /// <summary>One pixel, in two int parameters: a click moves it.</summary>
    Point,

    /// <summary>
    /// Any number of pixels - also none - in one string parameter ("x,y; x,y"): a click starts over,
    /// Shift + click adds one, Ctrl + click removes.
    /// </summary>
    Points,

    /// <summary>A box, in four int parameters: a drag from one corner to the other.</summary>
    Rectangle,

    /// <summary>
    /// Brush strokes, painted by dragging (Ctrl + drag erases), in one string parameter (see MaskStrokes), with the
    /// brush radius for new strokes in an int parameter. Draw mask.
    /// </summary>
    Strokes
}

/// <summary>
/// Says that some parameters of a node are a POSITION in its input image - one point, a list of points
/// (the seeds of region growing) or a rectangle (GrabCut's box) - so the editor can let the user click or
/// drag on the image instead of typing numbers.
/// Usage: <c>[PickOnImage(nameof(SeedX), nameof(SeedY))]</c>, <c>[PickOnImage(nameof(Seeds))]</c> or
/// <c>[PickOnImage(nameof(BoxX), nameof(BoxY), nameof(BoxWidth), nameof(BoxHeight))]</c>.
/// </summary>
/// <remarks>
/// <para>
/// Only metadata, like [Param]: the node still has ordinary parameters, saved and evaluated exactly as
/// before, and a CLI run never looks at this attribute. The editor reads it through the registry
/// (NodeDescriptor.Pick).
/// </para>
/// <para>
/// nameof(...) instead of string literals: renaming the property renames the argument too (or the code
/// stops compiling) - a typo cannot silently break the link. The registry still checks the names, because
/// nameof only guarantees that SOME member of that name exists, not that it is a [Param] of the right type.
/// </para>
/// <para>
/// One constructor per shape: the shape follows from the arguments, so an invalid combination ("a point
/// with a width") cannot even be written.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Class, AllowMultiple = false, Inherited = false)]
public sealed class PickOnImageAttribute : Attribute
{
    /// <summary>A list of points, all in the string parameter <paramref name="points"/> ("x,y; x,y").</summary>
    public PickOnImageAttribute(string points)
    {
        Shape = PickShape.Points;
        Points = points;
    }

    /// <summary>One point: <paramref name="x"/> = column, <paramref name="y"/> = row of the picked pixel.</summary>
    public PickOnImageAttribute(string x, string y)
    {
        Shape = PickShape.Point;
        X = x;
        Y = y;
    }

    /// <summary>A rectangle: top-left corner plus size, all in pixels.</summary>
    public PickOnImageAttribute(string x, string y, string width, string height)
    {
        Shape = PickShape.Rectangle;
        X = x;
        Y = y;
        Width = width;
        Height = height;
    }

    /// <summary>
    /// Brush strokes (<paramref name="shape"/> must be <see cref="PickShape.Strokes"/>): painted into the string
    /// parameter <paramref name="strokes"/>, with the radius of the next stroke in the int parameter
    /// <paramref name="brush"/>. A shape argument of its own, as two strings would be the point constructor.
    /// </summary>
    public PickOnImageAttribute(PickShape shape, string strokes, string brush)
    {
        Shape = shape;
        Strokes = strokes;
        Brush = brush;
    }

    public PickShape Shape { get; }

    /// <summary>Strokes only: name of the string parameter holding them (see MaskStrokes).</summary>
    public string? Strokes { get; }

    /// <summary>Strokes only: name of the int parameter with the brush radius for new strokes.</summary>
    public string? Brush { get; }


    /// <summary>Points only: name of the string parameter holding them (see PointListText).</summary>
    public string? Points { get; }

    /// <summary>Point and rectangle: name of the int parameter holding the column (left edge).</summary>
    public string? X { get; }

    /// <summary>Point and rectangle: name of the int parameter holding the row (top edge).</summary>
    public string? Y { get; }

    /// <summary>Rectangle only: name of the width parameter.</summary>
    public string? Width { get; }

    /// <summary>Rectangle only: name of the height parameter.</summary>
    public string? Height { get; }

    /// <summary>
    /// Id of the input whose image the coordinates refer to (the image the editor shows while picking).
    /// Null = the node's first input.
    /// </summary>
    public string? Input { get; set; }

    /// <summary>
    /// Id of the node's OWN output to pick on, instead of an input - for coordinates that only make sense on
    /// something the node computes (the notch filter's points lie on the spectrum, not on the photo). It must have
    /// the input's size. Null = pick on the input.
    /// </summary>
    public string? Output { get; set; }

    /// <summary>
    /// Id of the node's own mask output drawn in orange over the picked-on image (and hit by Ctrl + click when
    /// removing a point). Null = the node's previewed output, if that is a mask (Region growing, GrabCut).
    /// </summary>
    public string? Overlay { get; set; }
}
