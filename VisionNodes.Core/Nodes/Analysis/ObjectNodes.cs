using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

[Node("analysis.object-features", "Object features", Category = "Analysis",
    Description = "One row per object: area, perimeter, centroid, box, circularity, solidity, elongation, orientation...")]
public sealed class ObjectFeaturesNode : Node, ITableProducer
{
    public const string InputPort = "in";
    public const string TablePort = "table";
    public const string CountPort = "count";

    public ObjectFeaturesNode()
    {
        // Labels, not a mask: every row belongs to one label, so the table, the overlay numbers and
        // "Filter objects" all speak about the same objects. A mask goes through Connected components first.
        AddInput(InputPort, "Labels", PortType.Labels);
        AddOutput(TablePort, "Features", PortType.Table);
        AddOutput(CountPort, "Objects", PortType.Number);
    }

    [Param("Hu moments", Description = "Add the 7 Hu moment invariants (shape descriptors independent of position, size and rotation).")]
    public bool HuMoments
    {
        get => _huMoments;
        set => SetParameter(ref _huMoments, value);
    }
    private bool _huMoments;

    public IReadOnlyList<string> GetTableColumns(string outputPortId) => ObjectFeatures.Columns(HuMoments);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        MeasurementTable table = ObjectFeatures.Measure(inputs.GetImage(InputPort), HuMoments, cancellationToken);
        outputs.SetTable(TablePort, table);
        outputs.SetNumber(CountPort, table.Rows.Count);
    }
}

/// <summary>A feature by which objects can be filtered; each is a column of the Object features table.</summary>
public enum ObjectFeature
{
    [Description("Number of pixels.")]
    Area,

    [Description("Length of the outline in pixels.")]
    Perimeter,

    [Description("Diameter of a circle with the same area, in pixels.")]
    EquivalentDiameter,

    [Description("4 pi area / perimeter^2: 1 for a circle, smaller for anything else (digital circles reach about 0.9).")]
    Circularity,

    [Description("Area / area of the convex hull: 1 for convex shapes, smaller with notches and holes in the outline.")]
    Solidity,

    [Description("Ratio of the axes of the equivalent ellipse: 1 = round, 3 = three times longer than wide.")]
    Elongation,

    [Description("Of the equivalent ellipse: 0 = circle, close to 1 = a line.")]
    Eccentricity,

    [Description("Angle of the long axis in degrees, -90..90, counter-clockwise from horizontal.")]
    Orientation,

    [Description("Width of the bounding box in pixels.")]
    BoxWidth,

    [Description("Height of the bounding box in pixels.")]
    BoxHeight
}

[Node("analysis.filter-objects", "Filter objects", Category = "Analysis",
    Description = "Keeps only the objects whose feature (area, circularity, elongation...) lies between Minimum and Maximum.")]
public sealed class FilterObjectsNode : Node
{
    public const string LabelsPort = "labels";
    public const string TablePort = "table";
    public const string OutputPort = "out";
    public const string CountPort = "count";

    public FilterObjectsNode()
    {
        AddInput(LabelsPort, "Labels", PortType.Labels);
        AddInput(TablePort, "Features", PortType.Table);
        AddOutput(OutputPort, "Kept", PortType.Labels);
        AddOutput(CountPort, "Kept objects", PortType.Number);
    }

    [Param("Feature")]
    public ObjectFeature Feature
    {
        get => _feature;
        set => SetParameter(ref _feature, value);
    }
    private ObjectFeature _feature = ObjectFeature.Circularity;

    [Param("Minimum", Description = "Objects with a smaller value are removed.")]
    public double Minimum
    {
        get => _minimum;
        set => SetParameter(ref _minimum, value);
    }
    private double _minimum;

    [Param("Maximum", Description = "Objects with a larger value are removed.")]
    public double Maximum
    {
        get => _maximum;
        set => SetParameter(ref _maximum, value);
    }
    private double _maximum = 1_000_000;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat labels = inputs.GetImage(LabelsPort);
        MeasurementTable table = inputs.GetTable(TablePort);
        double low = Math.Min(Minimum, Maximum), high = Math.Max(Minimum, Maximum); // as in Canny: a range

        string column = ColumnOf(Feature);
        int labelColumn = table.IndexOf(ObjectFeatures.Label), valueColumn = table.IndexOf(column);
        if (labelColumn < 0 || valueColumn < 0)
        {
            throw new InvalidOperationException(
                $"The table has no '{column}' column: connect the Features output of Object features.");
        }

        // Decide per OBJECT (a row), then apply per PIXEL. NaN (e.g. circularity of a single pixel) is
        // never "between", so such objects are removed.
        var kept = new HashSet<int>(table.Rows
            .Where(row => row[valueColumn] >= low && row[valueColumn] <= high)
            .Select(row => (int)row[labelColumn]));

        // Bookkeeping per pixel (OpenCV has no "keep these label values" for int images; LUT works on
        // 8 bits only) - the same kind of loop as in Remove small objects.
        Mat result = outputs.CreateImage(OutputPort);
        labels.CopyTo(result);
        Span<int> pixels = result.AsSpan<int>(); // freshly allocated by CopyTo -> continuous
        for (int i = 0; i < pixels.Length; i++)
        {
            if (pixels[i] > 0 && !kept.Contains(pixels[i]))
            {
                pixels[i] = 0; // removed objects become background; watershed borders (-1) stay
            }
        }
        outputs.SetNumber(CountPort, kept.Count);
    }

    /// <summary>Which table column belongs to a feature (the names are defined once, in ObjectFeatures).</summary>
    public static string ColumnOf(ObjectFeature feature) => feature switch
    {
        ObjectFeature.Area => ObjectFeatures.Area,
        ObjectFeature.Perimeter => ObjectFeatures.Perimeter,
        ObjectFeature.EquivalentDiameter => ObjectFeatures.EquivalentDiameter,
        ObjectFeature.Circularity => ObjectFeatures.Circularity,
        ObjectFeature.Solidity => ObjectFeatures.Solidity,
        ObjectFeature.Elongation => ObjectFeatures.Elongation,
        ObjectFeature.Eccentricity => ObjectFeatures.Eccentricity,
        ObjectFeature.Orientation => ObjectFeatures.Orientation,
        ObjectFeature.BoxWidth => ObjectFeatures.BoxWidth,
        ObjectFeature.BoxHeight => ObjectFeatures.BoxHeight,
        _ => throw new ArgumentOutOfRangeException(nameof(feature), feature, null)
    };
}
