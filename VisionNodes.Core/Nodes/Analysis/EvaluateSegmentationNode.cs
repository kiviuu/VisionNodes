using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Analysis;

/// <summary>
/// How good the pipeline is: its objects against the true ones (usually from a <see cref="IO.GroundTruthNode"/>) -
/// precision, recall and F1 at an IoU threshold, plus a picture of what was right, wrong and missed - and the
/// foreground as a whole: Dice, the area difference and how far apart the outlines are (Hausdorff).
/// </summary>
/// <remarks>
/// The numbers are ordinary Number outputs: a batch run writes them per image into measurements.csv, a parameter sweep
/// compares them between settings - "which threshold gives the best F1?".
/// </remarks>
[Node("analysis.evaluate-segmentation", "Evaluate segmentation", Category = "Analysis",
    Description = "Found objects vs the ground truth: precision, recall and F1 (objects matched by IoU), Dice, area difference, " +
                  "Hausdorff distance of the outlines, and a picture of the errors.")]
public sealed class EvaluateSegmentationNode : Node
{
    public const string FoundPort = "found";
    public const string TruthPort = "truth";
    public const string ComparisonPort = "comparison";
    public const string PrecisionPort = "precision";
    public const string RecallPort = "recall";
    public const string F1Port = "f1";
    public const string CorrectPort = "correct";
    public const string WrongPort = "wrong";
    public const string MissedPort = "missed";
    public const string MeanIoUPort = "mean-iou";
    public const string PixelIoUPort = "pixel-iou";
    public const string DicePort = "dice";
    public const string AreaDifferencePort = "area-difference";
    public const string AreaDifferencePercentPort = "area-difference-percent";
    public const string HausdorffPort = "hausdorff";
    public const string Hausdorff95Port = "hausdorff-95";

    public EvaluateSegmentationNode()
    {
        AddInput(FoundPort, "Found", PortType.Labels);
        AddInput(TruthPort, "Truth", PortType.Labels);
        AddOutput(ComparisonPort, "Comparison", PortType.Image);
        AddOutput(F1Port, "F1", PortType.Number);
        AddOutput(PrecisionPort, "Precision", PortType.Number);
        AddOutput(RecallPort, "Recall", PortType.Number);
        AddOutput(CorrectPort, "Correct", PortType.Number);
        AddOutput(WrongPort, "Wrong", PortType.Number);
        AddOutput(MissedPort, "Missed", PortType.Number);
        AddOutput(MeanIoUPort, "Mean IoU", PortType.Number);
        AddOutput(PixelIoUPort, "Pixel IoU", PortType.Number);
        // The foreground as one mask (SegmentationOverlap). Added after the older outputs: the columns of earlier
        // batch results keep their order.
        AddOutput(DicePort, "Dice", PortType.Number);
        AddOutput(AreaDifferencePort, "Area difference", PortType.Number);
        // No value where they have no meaning: a percentage of an empty truth, a distance to a missing outline.
        AddOutput(AreaDifferencePercentPort, "Area difference %", PortType.Number, optional: true);
        AddOutput(HausdorffPort, "Hausdorff", PortType.Number, optional: true);
        AddOutput(Hausdorff95Port, "Hausdorff 95%", PortType.Number, optional: true);
    }

    [Param("IoU threshold", Min = 0.05, Max = 0.95, Step = 0.05,
        Description = "How much a found object must overlap a true one to count as correct: intersection / union. " +
                      "0.5 is the usual value; higher demands more exact outlines.")]
    public double IoUThreshold
    {
        get => _iouThreshold;
        set => SetParameter(ref _iouThreshold, value);
    }
    private double _iouThreshold = 0.5;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat found = inputs.GetImage(FoundPort), truth = inputs.GetImage(TruthPort);
        SegmentationScores scores = SegmentationEvaluation.Evaluate(found, truth, IoUThreshold, out Mat comparison);
        OverlapScores overlap = SegmentationOverlap.Measure(found, truth);
        outputs.SetImage(ComparisonPort, comparison);
        outputs.SetNumber(F1Port, scores.F1);
        outputs.SetNumber(PrecisionPort, scores.Precision);
        outputs.SetNumber(RecallPort, scores.Recall);
        outputs.SetNumber(CorrectPort, scores.Correct);
        outputs.SetNumber(WrongPort, scores.Wrong);
        outputs.SetNumber(MissedPort, scores.Missed);
        outputs.SetNumber(MeanIoUPort, scores.MeanIoU);
        outputs.SetNumber(PixelIoUPort, scores.PixelIoU);
        outputs.SetNumber(DicePort, overlap.Dice);
        outputs.SetNumber(AreaDifferencePort, overlap.AreaDifference);
        if (overlap.AreaDifferencePercent is { } percent)
        {
            outputs.SetNumber(AreaDifferencePercentPort, percent);
        }
        if (overlap.Hausdorff is { } hausdorff)
        {
            outputs.SetNumber(HausdorffPort, hausdorff);
        }
        if (overlap.Hausdorff95 is { } hausdorff95)
        {
            outputs.SetNumber(Hausdorff95Port, hausdorff95);
        }
    }
}
