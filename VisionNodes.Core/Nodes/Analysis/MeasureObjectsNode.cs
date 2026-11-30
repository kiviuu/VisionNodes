using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

/// <summary>Counts objects of a mask and summarises their area and perimeter.</summary>
/// <remarks>
/// <para>
/// Takes a MASK (not labels): everything it needs - per-object area and contour length - OpenCV
/// computes from a mask directly (connectedComponentsWithStats + findContours/arcLength). Measuring a
/// label map would need custom per-pixel code, because OpenCV has no "statistics per given label".
/// Label maps from watershed can still be measured later: their objects are separated by boundary
/// lines, so "labels &gt; 0" gives a mask with the same objects.
/// </para>
/// <para>
/// Only summary numbers for now. Per-object values (a table: one row per object) need a new port
/// type; that will come with the batch pipeline, which should write them to CSV.
/// </para>
/// </remarks>
[Node("analysis.measure-objects", "Measure objects", Category = "Analysis",
    Description = "Number of objects, total and mean area, mean perimeter (pixels, 8-connectivity).")]
public sealed class MeasureObjectsNode : Node
{
    public const string InputPort = "in";
    public const string CountPort = "count";
    public const string TotalAreaPort = "total-area";
    public const string MeanAreaPort = "mean-area";
    public const string MeanPerimeterPort = "mean-perimeter";

    public MeasureObjectsNode()
    {
        AddInput(InputPort, "Mask", PortType.BinaryMask);
        AddOutput(CountPort, "Objects", PortType.Number);
        AddOutput(TotalAreaPort, "Total area", PortType.Number);
        AddOutput(MeanAreaPort, "Mean area", PortType.Number);
        AddOutput(MeanPerimeterPort, "Mean perimeter", PortType.Number);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        IReadOnlyList<ObjectMeasurement> objects = ObjectMeasurements.Measure(inputs.GetImage(InputPort));

        int count = objects.Count;
        long totalArea = objects.Sum(o => (long)o.Area);
        double totalPerimeter = objects.Sum(o => o.Perimeter);

        outputs.SetNumber(CountPort, count);
        outputs.SetNumber(TotalAreaPort, totalArea);
        // No objects: report 0 instead of 0 / 0 = NaN. NaN would also be rejected by the
        // evaluator's output check (Number outputs must be finite).
        outputs.SetNumber(MeanAreaPort, count == 0 ? 0 : (double)totalArea / count);
        outputs.SetNumber(MeanPerimeterPort, count == 0 ? 0 : totalPerimeter / count);
    }
}
