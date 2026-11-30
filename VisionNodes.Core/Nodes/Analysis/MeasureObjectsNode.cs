using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

/// <summary>Counts objects and summarises their area and perimeter (own implementation).</summary>
/// <remarks>
/// Only summary numbers for now. Per-object values (a table: one row per object) need a new port
/// type; that will come with the batch pipeline, which should write them to CSV.
/// </remarks>
[Node("analysis.measure-objects", "Measure objects", Category = "Analysis",
    Description = "Number of objects, total and mean area, mean perimeter (in pixels).")]
public sealed class MeasureObjectsNode : Node
{
    public const string InputPort = "in";
    public const string CountPort = "count";
    public const string TotalAreaPort = "total-area";
    public const string MeanAreaPort = "mean-area";
    public const string MeanPerimeterPort = "mean-perimeter";

    public MeasureObjectsNode()
    {
        AddInput(InputPort, "Labels", PortType.Labels);
        AddOutput(CountPort, "Objects", PortType.Number);
        AddOutput(TotalAreaPort, "Total area", PortType.Number);
        AddOutput(MeanAreaPort, "Mean area", PortType.Number);
        AddOutput(MeanPerimeterPort, "Mean perimeter", PortType.Number);
    }

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        ObjectMeasurementResult result = ObjectMeasurements.Measure(inputs.GetImage(InputPort));

        int count = 0;
        long totalArea = 0;
        long totalPerimeter = 0;
        foreach (int label in result.Labels)
        {
            count++;
            totalArea += result.Area[label];
            totalPerimeter += result.Perimeter[label];
        }

        outputs.SetNumber(CountPort, count);
        outputs.SetNumber(TotalAreaPort, totalArea);
        // No objects: report 0 instead of 0 / 0 = NaN. NaN would also be rejected by the
        // evaluator's output check (Number outputs must be finite).
        outputs.SetNumber(MeanAreaPort, count == 0 ? 0 : (double)totalArea / count);
        outputs.SetNumber(MeanPerimeterPort, count == 0 ? 0 : (double)totalPerimeter / count);
    }
}
