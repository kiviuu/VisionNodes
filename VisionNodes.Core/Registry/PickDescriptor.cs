using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Registry;

/// <summary>A point or a rectangle in image pixels. A point has <see cref="Width"/> = <see cref="Height"/> = 0.</summary>
public readonly record struct PickRegion(int X, int Y, int Width, int Height);

/// <summary>
/// The checked, ready-to-use form of <see cref="PickOnImageAttribute"/>: reads and writes the picked
/// point(s) / rectangle of a node, whichever parameters hold them. Built once by the registry, like
/// <see cref="ParameterDescriptor"/>.
/// </summary>
/// <remarks>
/// Every shape is read and written as a LIST of regions - one point, one rectangle, or any number of points.
/// The editor then needs only one code path: replace = write one, add = write the list plus one,
/// remove = write the list minus some.
/// </remarks>
public sealed class PickDescriptor
{
    private readonly ParameterDescriptor? _points;
    private readonly ParameterDescriptor? _x, _y, _width, _height;

    private PickDescriptor(PickShape shape, string inputPortId, ParameterDescriptor? points,
        ParameterDescriptor? x, ParameterDescriptor? y, ParameterDescriptor? width, ParameterDescriptor? height)
    {
        Shape = shape;
        InputPortId = inputPortId;
        _points = points;
        _x = x;
        _y = y;
        _width = width;
        _height = height;
    }

    internal static PickDescriptor ForPoints(string input, ParameterDescriptor points) =>
        new(PickShape.Points, input, points, null, null, null, null);

    internal static PickDescriptor ForPoint(string input, ParameterDescriptor x, ParameterDescriptor y) =>
        new(PickShape.Point, input, null, x, y, null, null);

    internal static PickDescriptor ForRectangle(string input, ParameterDescriptor x, ParameterDescriptor y,
        ParameterDescriptor width, ParameterDescriptor height) =>
        new(PickShape.Rectangle, input, null, x, y, width, height);

    internal static PickDescriptor ForStrokes(string input, ParameterDescriptor strokes, ParameterDescriptor brush) =>
        new(PickShape.Strokes, input, strokes, null, null, null, null) { _brush = brush };

    private ParameterDescriptor? _brush;

    /// <summary>Strokes: the radius the next stroke gets (the brush circle under the mouse); 0 for other shapes.</summary>
    public int BrushRadius(Node node) => _brush is null ? 0 : (int)_brush.GetValue(node)!;

    /// <summary>Strokes: adds one painted / erased stroke at the end of the node's strokes (through the setter).</summary>
    /// <exception cref="InvalidOperationException">Not a strokes pick.</exception>
    public void AddStroke(Node node, MaskStroke stroke)
    {
        if (Shape != PickShape.Strokes)
        {
            throw new InvalidOperationException($"A {Shape} pick holds no strokes.");
        }
        _points!.SetValue(node, MaskStrokes.Append((string?)_points.GetValue(node), stroke));
    }

    public PickShape Shape { get; }


    /// <summary>The input whose image the coordinates refer to.</summary>
    public string InputPortId { get; }

    /// <summary>The node's own output to pick on instead of the input (PickOnImageAttribute.Output); null = the input.</summary>
    public string? OutputPortId { get; private set; }

    /// <summary>The node's own mask output drawn over the picked-on image (PickOnImageAttribute.Overlay); null = default.</summary>
    public string? OverlayPortId { get; private set; }

    /// <summary>Sets the two optional ports; only while the registry builds the descriptor.</summary>
    internal PickDescriptor WithPorts(string? output, string? overlay)
    {
        OutputPortId = output;
        OverlayPortId = overlay;
        return this;
    }

    /// <summary>Any number of points can be picked (Shift + click adds, Ctrl + click removes).</summary>
    public bool IsPointList => Shape == PickShape.Points;

    /// <summary>The parameters that hold the pick, in order (e.g. for tests and tooltips).</summary>
    public IEnumerable<ParameterDescriptor> Parameters =>
        new[] { _points, _brush, _x, _y, _width, _height }.OfType<ParameterDescriptor>();

    /// <summary>
    /// The node's current pick: one region for a point or a rectangle, 0..n points for a list. Points the user
    /// mistyped in the text are left out - the node itself reports them when it runs.
    /// </summary>
    public IReadOnlyList<PickRegion> Read(Node node)
    {
        if (Shape == PickShape.Strokes)
        {
            return []; // nothing to mark: the painted mask itself is shown over the image
        }
        if (_points is not null)
        {
            try
            {
                return PointListText.Parse((string?)_points.GetValue(node), _points.DisplayName)
                    .Select(p => new PickRegion(p.X, p.Y, 0, 0))
                    .ToList();
            }
            catch (FormatException)
            {
                return []; // only for drawing the markers; the node shows the error
            }
        }
        return
        [
            new PickRegion((int)_x!.GetValue(node)!, (int)_y!.GetValue(node)!,
                _width is null ? 0 : (int)_width.GetValue(node)!,
                _height is null ? 0 : (int)_height.GetValue(node)!)
        ];
    }

    /// <summary>
    /// Writes the pick into the node's parameters (through their setters, so the node's Version changes and
    /// the evaluation recomputes it). A point or a rectangle takes exactly one region; a list any number,
    /// none included. Points ignore the size.
    /// </summary>
    public void Write(Node node, IReadOnlyList<PickRegion> regions)
    {
        ArgumentNullException.ThrowIfNull(regions);
        if (Shape == PickShape.Strokes)
        {
            throw new InvalidOperationException("Strokes are added one by one (AddStroke), not written as regions.");
        }
        if (_points is not null)
        {
            _points.SetValue(node, PointListText.Format(regions.Select(r => (r.X, r.Y))));
            return;
        }
        if (regions.Count != 1)
        {
            throw new ArgumentException($"A {Shape} pick holds exactly one region, got {regions.Count}.", nameof(regions));
        }
        PickRegion region = regions[0];
        _x!.SetValue(node, region.X);
        _y!.SetValue(node, region.Y);
        _width?.SetValue(node, region.Width);
        _height?.SetValue(node, region.Height);
    }
}
