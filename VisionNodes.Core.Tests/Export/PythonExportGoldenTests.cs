using System.Runtime.InteropServices;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Export.Python;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Color;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.Frequency;
using VisionNodes.Core.Nodes.Geometry;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Morphology;
using VisionNodes.Core.Nodes.Noise;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Export;

/// <summary>
/// The proof that an exported script computes what the app computes: every node type, in many parameter variants,
/// is evaluated by the app AND by its generated Python, and the results are compared - images pixel by pixel,
/// numbers and tables value by value. Needs Python (see PythonEnvironment); skipped without it.
/// </summary>
public class PythonExportGoldenTests(PythonGoldenFixture fixture) : IClassFixture<PythonGoldenFixture>
{
    public static TheoryData<string> Cases()
    {
        var data = new TheoryData<string>();
        foreach (GoldenCase golden in GoldenCases.All())
        {
            data.Add(golden.Id);
        }
        return data;
    }

    /// <summary>
    /// The cases whose RIGHT result is an error - both sides must fail there. Only settings that ARE invalid: a case
    /// that starts failing on both sides for another reason would otherwise pass unnoticed.
    /// </summary>
    [PythonFact]
    public void OnlyInvalidSettings_FailOnBothSides()
    {
        // Nothing picked yet (region growing without a seed, perspective without its 4 corners), a crop off the image.
        Assert.All(fixture.BothFail, pair => Assert.True(
            pair.Key.StartsWith("segmentation.region-growing/", StringComparison.Ordinal) && pair.Value.Contains("seed")
            || pair.Key.StartsWith("geometry.perspective/", StringComparison.Ordinal) && pair.Value.Contains("4 corners")
            || pair.Key == "geometry.crop/outside",
            $"{pair.Key} fails on both sides: {pair.Value}"));
        Assert.Contains("segmentation.region-growing/defaults", fixture.BothFail.Keys);
        Assert.Contains("geometry.perspective/defaults", fixture.BothFail.Keys);
        Assert.Contains("geometry.crop/outside", fixture.BothFail.Keys);
        Assert.DoesNotContain(fixture.BothFail.Keys, id => id.EndsWith("/seeds", StringComparison.Ordinal)
                                                           || id.StartsWith("geometry.perspective/corners", StringComparison.Ordinal));
    }

    [PythonTheory]
    [MemberData(nameof(Cases))]
    public void ExportedScript_ComputesWhatTheAppComputes(string id)
    {
        Assert.True(fixture.Problems.ContainsKey(id), $"Case '{id}' was not run.");
        string? problem = fixture.Problems[id];
        Assert.True(problem is null, problem);
    }
}

/// <summary>One node in one parameter setting.</summary>
/// <param name="MaskInput">Feed the mask sample into Image inputs (geometry: "a mask stays a mask").</param>
/// <param name="Input">
/// Own values for some inputs, by port id (a truth that differs from what was found); null = the sample. The case
/// owns what it returns: disposed after the run.
/// </param>
/// <param name="Unconnected">Optional inputs left unconnected (the node's own way to start without them).</param>
public sealed record GoldenCase(string Id, Func<Node> Create, bool MaskInput = false, Func<string, Mat?>? Input = null,
    IReadOnlyCollection<string>? Unconnected = null);

/// <summary>Every node type x (defaults, every other enum value, every bool flipped, other numbers) + special settings.</summary>
internal static class GoldenCases
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();

    public static IReadOnlyList<GoldenCase> All()
    {
        var cases = new List<GoldenCase>();
        foreach (NodeDescriptor descriptor in Registry.Nodes.Where(d => !d.IsHidden
                     && d.NodeType != typeof(LoadImageNode) && d.NodeType != typeof(ImageFolderNode)
                     && d.NodeType != typeof(VideoNode) && d.NodeType != typeof(CameraNode) && d.NodeType != typeof(OutputNode) && d.NodeType != typeof(GroundTruthNode)
                     && d.NodeType != typeof(YoloDetectorNode) && d.NodeType != typeof(YoloSegmentationNode)
                     && d.NodeType != typeof(YoloClassifierNode))) // need a model file: own cases below
        {
            cases.Add(new GoldenCase($"{descriptor.TypeId}/defaults", descriptor.Create));
            foreach (ParameterDescriptor parameter in descriptor.Parameters)
            {
                foreach ((string label, object value) in Variants(parameter))
                {
                    cases.Add(new GoldenCase($"{descriptor.TypeId}/{parameter.Name}={label}", () =>
                    {
                        Node node = descriptor.Create();
                        parameter.SetValue(node, value);
                        return node;
                    }));
                }
            }
        }

        // Settings the generic variants miss.
        cases.Add(Special<RegionGrowingNode>("seeds", n => n.Seeds = "20,20; 46,26"));
        cases.Add(Special<RegionGrowingNode>("seeds-floating-8", n => { n.Seeds = "20,20"; n.Mode = GrowingMode.Floating; n.Connectivity = Connectivity.Eight; }));
        cases.Add(Special<GrabCutNode>("box", n => { n.BoxX = 8; n.BoxY = 6; n.BoxWidth = 40; n.BoxHeight = 30; }));
        cases.Add(Special<HitOrMissNode>("custom-rotations", n => { n.Pattern = HitOrMissPattern.Custom; n.Rotations = true; }));
        cases.Add(Special<ColorThresholdNode>("hue-wraps", n => { n.Min1 = 170; n.Max1 = 10; }));
        cases.Add(Special<AddNoiseNode>("seed-0", n => n.Seed = 0));
        cases.Add(Special<SaltAndPepperNode>("seed-0", n => n.Seed = 0));
        cases.Add(Special<ContoursNode>("holes-per-object", n => { n.Holes = true; n.Color = OverlayColor.PerObject; }));
        cases.Add(Special<HoughLinesNode>("few-votes", n => { n.Votes = 10; n.MinLength = 8; }));
        cases.Add(Special<HoughCirclesNode>("few-votes", n => { n.Votes = 8; n.MinDistance = 8; n.EdgeThreshold = 60; }));
        cases.Add(Special<TemplateMatchNode>("low-threshold", n => { n.Threshold = 0.2; n.MaxMatches = 5; }));
        cases.Add(Special<FilterObjectsNode>("area", n => { n.Feature = ObjectFeature.Area; n.Minimum = 20; n.Maximum = 400; }));
        cases.Add(Special<LabelOverlayNode>("numbers", n => { n.Numbers = true; n.Outline = 2; }));
        cases.Add(Special<DatasetNode>("two-classes", n => n.ClassName = "fire, smoke"));
        cases.Add(Special<DatasetNode>("coco-polygons", n => { n.Format = DatasetFormat.Coco; n.Shapes = AnnotationShape.Polygons; }));
        cases.Add(Special<DatasetNode>("classification", n => { n.Format = DatasetFormat.Classification; n.ClassName = "fire, smoke"; }));
        cases.Add(Special<DatasetNode>("classification-no-background", n => { n.Format = DatasetFormat.Classification; n.BackgroundClass = ""; }));

        // The YOLO detector with the tests' tiny model (a real ONNX file): the sample picture (64 x 48) is letterboxed,
        // its colours become confidences; overlapping boxes, both output layouts, a class filter, three classes.
        cases.Add(Special<YoloDetectorNode>("tiny", n => n.ModelPath = Nodes.TinyYoloModel.File()));
        cases.Add(Special<YoloDetectorNode>("overlapping", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2); n.Confidence = 0.1; }));
        cases.Add(Special<YoloDetectorNode>("overlap-high", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2); n.Confidence = 0.1; n.Overlap = 0.9; }));
        cases.Add(Special<YoloDetectorNode>("three-classes", n => { n.ModelPath = Nodes.TinyYoloModel.File(classes: 3, size: 96, grid: 4, boxScale: 1.5); n.Confidence = 0.05; }));
        cases.Add(Special<YoloDetectorNode>("only-classes", n => { n.ModelPath = Nodes.TinyYoloModel.File(classes: 3, size: 96, grid: 4, boxScale: 1.5); n.Confidence = 0.05; n.Classes = "blue, 0"; }));
        cases.Add(Special<YoloDetectorNode>("end-to-end", n => { n.ModelPath = Nodes.TinyYoloModel.File(size: 60, grid: 3, endToEnd: true); n.Confidence = 0.1; }));
        cases.Add(Special<YoloDetectorNode>("mask-in", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2); n.Confidence = 0.1; }, mask: true));
        cases.Add(Special<YoloDetectorNode>("segmentation-model", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2, masks: 2); n.Confidence = 0.1; }));
        // YOLO segmentation: the masks from the prototypes (two of them), through the letterbox; end-to-end; a filter.
        cases.Add(Special<YoloSegmentationNode>("tiny", n => n.ModelPath = Nodes.TinyYoloModel.File(masks: 1)));
        cases.Add(Special<YoloSegmentationNode>("overlapping", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2, masks: 2); n.Confidence = 0.1; }));
        cases.Add(Special<YoloSegmentationNode>("three-classes", n => { n.ModelPath = Nodes.TinyYoloModel.File(classes: 3, size: 96, grid: 4, boxScale: 1.5, masks: 3); n.Confidence = 0.05; n.Classes = "red, blue"; }));
        cases.Add(Special<YoloSegmentationNode>("end-to-end", n => { n.ModelPath = Nodes.TinyYoloModel.File(size: 60, grid: 3, endToEnd: true, masks: 1); n.Confidence = 0.1; }));
        cases.Add(Special<YoloSegmentationNode>("mask-in", n => { n.ModelPath = Nodes.TinyYoloModel.File(boxScale: 2, masks: 1); n.Confidence = 0.1; }, mask: true));
        // YOLO classifier: the centre crop (shrunk with INTER_AREA, enlarged bilinearly), softmax, the top-5 table.
        cases.Add(Special<YoloClassifierNode>("tiny", n => n.ModelPath = Nodes.TinyYoloModel.ClassifierFile(classes: 3)));
        cases.Add(Special<YoloClassifierNode>("seven-classes", n => n.ModelPath = Nodes.TinyYoloModel.ClassifierFile(classes: 7, size: 48, sharpness: 2)));
        cases.Add(Special<YoloClassifierNode>("large-input", n => n.ModelPath = Nodes.TinyYoloModel.ClassifierFile(size: 512)));
        cases.Add(Special<YoloClassifierNode>("mask-in", n => n.ModelPath = Nodes.TinyYoloModel.ClassifierFile(), mask: true));

        // The Python node: every port type, both colour orders, a mask in - converted alike in the app's worker and the script.
        cases.Add(PythonCase("all-outputs", "image: Gray -> mask: Mask, regions: Labels, scaled: Image, count: Number", """
            import numpy as np

            def process(image):
                mask = image > 100
                return {"count": float(mask.sum()), "mask": mask, "regions": np.where(mask, 3, 0), "scaled": image / 510.0}
            """));
        cases.Add(PythonCase("colour-bgr", "image: Image, k: Number -> result: Image", """
            def process(image, k):
                out = image.copy()
                out[..., 0] = out[..., 0] // 2 + int(k) % 7
                return out
            """, n => n.Colors = ColorOrder.Bgr));
        cases.Add(PythonCase("colour-rgb", "image: Image, k: Number -> result: Image", """
            def process(image, k):
                out = image.copy()
                out[..., 0] = out[..., 0] // 2 + int(k) % 7
                return out
            """));
        cases.Add(PythonCase("mask-in", "mask: Mask -> inverted: Mask, area: Number", """
            def process(mask):
                return ~mask, float(mask.mean())
            """));
        // The panel's values of the code's variables reach the script too (each type; one left at the code's value).
        cases.Add(PythonCase("variables", "image: Gray -> result: Image, used: Number", """
            level: int = 100        # 0..255
            gain: float = 1.0       # 0..4
            invert: bool = False
            mode: str = "above"     # above | below

            def process(image):
                mask = image > level if mode == "above" else image < level
                out = mask * gain * 100.0
                return (255 - out if invert else out).clip(0, 255).astype("uint8"), float(isinstance(gain, float))
            """, n => { n.SetVariable("level", 60L); n.SetVariable("gain", 2L); n.SetVariable("mode", "below"); }));

        // Evaluate segmentation against a truth that differs: objects moved, one missing, one extra far away (the
        // Hausdorff distance and its 95th percentile), and an empty truth (no percentage, no distance).
        cases.Add(Special<EvaluateSegmentationNode>("other-truth", _ => { }, input: port => port == EvaluateSegmentationNode.TruthPort ? Golden.OtherTruth() : null));
        cases.Add(Special<EvaluateSegmentationNode>("empty-truth", _ => { }, input: port => port == EvaluateSegmentationNode.TruthPort ? new Mat(48, 64, MatType.CV_32SC1, Scalar.All(0)) : null));
        cases.Add(Special<EvaluateSegmentationNode>("empty-found", _ => { }, input: port => port == EvaluateSegmentationNode.FoundPort ? new Mat(48, 64, MatType.CV_32SC1, Scalar.All(0)) : null));

        // Active contour: the box start (default and drawn), GVF, the balloon both ways, the line weight, few points.
        string[] noStart = [ActiveContourNode.StartPort];
        cases.Add(Special<ActiveContourNode>("box", _ => { }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("box-drawn", n => { n.BoxX = 8; n.BoxY = 5; n.BoxWidth = 30; n.BoxHeight = 30; n.Sigma = 1.5; }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("box-over-the-edge", n => { n.BoxX = 50; n.BoxY = 30; n.BoxWidth = 40; n.BoxHeight = 40; }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("gvf", n => { n.Force = SnakeForce.GradientVectorFlow; n.GvfIterations = 30; }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("gvf-from-mask-line", n => { n.Force = SnakeForce.GradientVectorFlow; n.LineWeight = -0.5; n.GvfMu = 0.1; }));
        cases.Add(Special<ActiveContourNode>("balloon-inflate", n => { n.Balloon = 0.05; n.Points = 60; }));
        cases.Add(Special<ActiveContourNode>("balloon-deflate", n => { n.Balloon = -0.03; n.Beta = 1; }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("stiff-few-points", n => { n.Points = 8; n.Beta = 20; n.Gamma = 0.001; n.Sigma = 0; }, unconnected: noStart));
        cases.Add(Special<ActiveContourNode>("colour-image", n => n.LineWeight = 1, unconnected: noStart));

        // Level set: both models from the box (default and drawn) and the checkerboard, the colour image (vector
        // Chan-Vese), the balloon both ways and off, a fixed threshold, no smoothing, more smoothing.
        string[] noLevelStart = [LevelSetNode.StartPort];
        cases.Add(Special<LevelSetNode>("box", _ => { }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("box-drawn", n => { n.BoxX = 10; n.BoxY = 6; n.BoxWidth = 25; n.BoxHeight = 20; n.Smoothing = 2; }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("checkerboard", n => { n.Start = LevelSetStart.Checkerboard; n.SquareSize = 4; }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("checkerboard-lambdas", n => { n.Start = LevelSetStart.Checkerboard; n.Lambda1 = 3; n.Lambda2 = 0.5; n.Smoothing = 0; }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("geodesic-box", n => n.Model = LevelSetModel.Geodesic, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("geodesic-grow", n => { n.Model = LevelSetModel.Geodesic; n.Balloon = 1.5; n.BoxX = 20; n.BoxY = 15; n.BoxWidth = 12; n.BoxHeight = 12; }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("geodesic-threshold", n => { n.Model = LevelSetModel.Geodesic; n.Threshold = 0.3; n.EdgeSigma = 1; n.EdgeAlpha = 1000; n.Smoothing = 3; }, unconnected: noLevelStart));
        cases.Add(Special<LevelSetNode>("geodesic-no-balloon", n => { n.Model = LevelSetModel.Geodesic; n.Balloon = 0; }));
        cases.Add(Special<LevelSetNode>("geodesic-checkerboard", n => { n.Model = LevelSetModel.Geodesic; n.Start = LevelSetStart.Checkerboard; }, unconnected: noLevelStart));

        // Frequency domain: every pass with every shape that has its own formula (band: the infinite fractions at the
        // centre and on the ring), the stretched result, a mask in; the notch filter with real points (and their mirrors).
        cases.Add(Special<FrequencyFilterNode>("band-pass-butterworth", n => { n.Pass = FrequencyPass.BandPass; n.Shape = FilterShape.Butterworth; n.Cutoff = 8; n.Bandwidth = 4; n.Order = 3; n.Scaling = ResultScaling.Stretch; }));
        cases.Add(Special<FrequencyFilterNode>("band-stop-gaussian", n => { n.Pass = FrequencyPass.BandStop; n.Shape = FilterShape.Gaussian; n.Cutoff = 6; n.Bandwidth = 3; }));
        cases.Add(Special<FrequencyFilterNode>("band-stop-ideal", n => { n.Pass = FrequencyPass.BandStop; n.Shape = FilterShape.Ideal; n.Cutoff = 5; n.Bandwidth = 2; }));
        cases.Add(Special<FrequencyFilterNode>("high-pass-ideal", n => { n.Pass = FrequencyPass.HighPass; n.Shape = FilterShape.Ideal; n.Cutoff = 4; }));
        cases.Add(Special<FrequencyFilterNode>("high-pass-clip", n => { n.Pass = FrequencyPass.HighPass; n.Cutoff = 4; n.Scaling = ResultScaling.Clip; }));
        cases.Add(Special<FrequencyFilterNode>("low-pass-butterworth", n => { n.Shape = FilterShape.Butterworth; n.Cutoff = 5; n.Order = 1; }));
        cases.Add(Special<FrequencyFilterNode>("mask-in", n => n.Cutoff = 6, mask: true));
        // Draw mask: paint, erase over it, a one-point dab; strokes over the image's edge; inverted.
        cases.Add(Special<DrawMaskNode>("strokes", n => n.Strokes = "+3: 5,5 30,20 40,40; -2: 20,10 25,30 35,32; +1: 60,45"));
        cases.Add(Special<DrawMaskNode>("over-the-edge-inverted", n => { n.Strokes = "+6: -5,10 70,10; -4: 32,-3 32,60"; n.Invert = true; }));
        cases.Add(Special<DrawMaskNode>("mask-in", n => n.Strokes = "+8: 10,10 50,40", mask: true));
        cases.Add(Special<NotchFilterNode>("points", n => { n.Points = "40,20; 32,30"; n.Radius = 3; }));
        cases.Add(Special<NotchFilterNode>("points-gaussian", n => { n.Points = "10,5"; n.Shape = FilterShape.Gaussian; n.Radius = 2.5; }));
        cases.Add(Special<NotchFilterNode>("points-ideal", n => { n.Points = "0,0; 63,47"; n.Shape = FilterShape.Ideal; n.Radius = 4; }));
        cases.Add(Special<SpectrumNode>("mask-in", _ => { }, mask: true));

        // Geometry: real rectangles and corners, sizes, and a mask in (it must come out as a mask: 0 / 255 only).
        cases.Add(Special<CropNode>("box", n => { n.X = 10; n.Y = 8; n.Width = 30; n.Height = 20; }));
        cases.Add(Special<CropNode>("clipped", n => { n.X = 50; n.Y = 30; n.Width = 30; n.Height = 30; }));
        cases.Add(Special<CropNode>("outside", n => { n.X = 100; n.Y = 100; n.Width = 10; n.Height = 10; }));
        cases.Add(Special<ResizeNode>("fit", n => { n.Mode = ResizeMode.FitInside; n.Width = 40; n.Height = 40; }));
        cases.Add(Special<ResizeNode>("exact", n => { n.Mode = ResizeMode.ExactSize; n.Width = 33; n.Height = 21; }));
        cases.Add(Special<ResizeNode>("mask-linear", n => { n.Scale = 1.7; n.Interpolation = ResizeInterpolation.Linear; }, mask: true));
        cases.Add(Special<ResizeNode>("mask-lanczos", n => { n.Scale = 0.6; n.Interpolation = ResizeInterpolation.Lanczos; }, mask: true));
        cases.Add(Special<RotateNode>("enlarge", n => { n.Angle = 30; n.Enlarge = true; }));
        cases.Add(Special<RotateNode>("replicate", n => { n.Angle = -45; n.Background = BorderFill.Replicate; }));
        cases.Add(Special<RotateNode>("mask-enlarge", n => { n.Angle = 20; n.Enlarge = true; }, mask: true));
        cases.Add(Special<PadNode>("square", n => n.Mode = PadMode.Square));
        cases.Add(Special<PadNode>("to-size", n => { n.Mode = PadMode.ToSize; n.Width = 80; n.Height = 70; }));
        cases.Add(Special<PadNode>("mask-white", n => n.Fill = BorderFill.White, mask: true));
        cases.Add(Special<FlipNode>("mask-transpose", n => n.Operation = FlipOperation.Transpose, mask: true));
        cases.Add(Special<PerspectiveNode>("corners", n => n.Corners = "58,4; 6,5; 61,44; 2,41"));
        cases.Add(Special<PerspectiveNode>("corners-size", n => { n.Corners = "6,5; 58,4; 61,44; 2,41"; n.Width = 40; n.Height = 30; }));
        cases.Add(Special<PerspectiveNode>("mask", n => n.Corners = "6,5; 58,4; 61,44; 2,41", mask: true));
        return cases;
    }

    /// <summary>A Python node with its own code (approved, as if typed by the user).</summary>
    private static GoldenCase PythonCase(string label, string signature, string code, Action<PythonNode>? change = null) =>
        new($"{Registry.GetDescriptorOf<PythonNode>().TypeId}/{label}", () =>
        {
            PythonNode node = Scripting.PythonNodeTestRuntime.Node(signature, code);
            change?.Invoke(node);
            return node;
        });

    private static GoldenCase Special<TNode>(string label, Action<TNode> change, bool mask = false, Func<string, Mat?>? input = null,
        IReadOnlyCollection<string>? unconnected = null) where TNode : Node, new() =>
        new($"{Registry.GetDescriptorOf<TNode>().TypeId}/{label}", () =>
        {
            var node = new TNode();
            change(node);
            return node;
        }, mask, input, unconnected);

    private static IEnumerable<(string Label, object Value)> Variants(ParameterDescriptor parameter)
    {
        if (parameter.ValueType.IsEnum)
        {
            foreach (ChoiceDescriptor choice in parameter.Choices.Where(c => !Equals(c.Value, parameter.DefaultValue)))
            {
                yield return (choice.Name, choice.Value);
            }
        }
        else if (parameter.ValueType == typeof(bool))
        {
            yield return ((!(bool)parameter.DefaultValue!).ToString(), !(bool)parameter.DefaultValue!);
        }
        else if (parameter.IsNumeric && double.IsFinite(parameter.Min) && double.IsFinite(parameter.Max))
        {
            // Somewhere in the lower third of the range: different from the default, not an extreme.
            double value = parameter.Min + 0.3 * (parameter.Max - parameter.Min);
            // (object) on both branches: otherwise "?:" would turn the int into a double too.
            object typed = parameter.ValueType == typeof(int) ? (object)(int)Math.Round(value) : Math.Round(value, 3);
            if (!Equals(typed, parameter.DefaultValue))
            {
                yield return (Convert.ToString(typed, System.Globalization.CultureInfo.InvariantCulture)!, typed);
            }
        }
    }
}

/// <summary>Special inputs of golden cases.</summary>
internal static class Golden
{
    /// <summary>A truth (64 x 48 labels) that differs from the sample's objects: moved, one missing, a far speck.</summary>
    public static Mat OtherTruth()
    {
        var truth = new Mat(48, 64, MatType.CV_32SC1, Scalar.All(0));
        Cv2.Circle(truth, new Point(22, 21), 11, Scalar.All(1), -1);            // the disc, a little larger and moved
        Cv2.Rectangle(truth, new Rect(36, 8, 22, 12), Scalar.All(2), -1);       // the box, moved
        Cv2.Rectangle(truth, new Rect(60, 44, 2, 2), Scalar.All(3), -1);        // far from everything found
        return truth;                                                            // (the ring and the speck: missed)
    }
}

/// <summary>
/// Runs every golden case once: the app's result in C#, the exported script in ONE Python process (starting Python
/// for each of hundreds of cases would take minutes), then the comparison. Each theory row reads its verdict.
/// </summary>
public sealed class PythonGoldenFixture : IDisposable
{
    private static readonly NodeRegistry Registry = NodeRegistry.CreateDefault();
    private static readonly JsonSerializerOptions Json = new() { NumberHandling = JsonNumberHandling.AllowNamedFloatingPointLiterals };
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-golden", Guid.NewGuid().ToString("N"));

    /// <summary>Case id -> what is wrong (null = the script computes what the app computes).</summary>
    public Dictionary<string, string?> Problems { get; } = new();

    /// <summary>
    /// Cases where the app AND the script fail (an error is the expected result there): case id -> the app's message.
    /// Checked separately, so that "both fail" cannot quietly hide a broken translation.
    /// </summary>
    public Dictionary<string, string> BothFail { get; } = new();

    public PythonGoldenFixture()
    {
        if (PythonEnvironment.Executable is not { } python)
        {
            return;
        }
        Directory.CreateDirectory(_folder);
        Scripting.PythonNodeTestRuntime.Install(); // the app's side of the Python node needs its worker
        using Samples samples = Samples.Create();
        var expected = new List<(GoldenCase Case, string Folder, AppResult Result)>();
        int index = 0;
        foreach (GoldenCase golden in GoldenCases.All())
        {
            string folder = Path.Combine(_folder, $"case_{index++:D4}");
            Directory.CreateDirectory(folder);
            expected.Add((golden, folder, Prepare(golden, folder, samples)));
        }

        string harness = Path.Combine(_folder, "harness.py");
        File.WriteAllText(harness, Harness);
        (int exit, string output) = PythonEnvironment.Run(python, [harness, _folder], TimeSpan.FromMinutes(10));
        foreach ((GoldenCase golden, string folder, AppResult result) in expected)
        {
            Problems[golden.Id] = exit != 0 ? $"The Python harness failed: {output}" : Compare(golden, folder, result);
            if (Problems[golden.Id] is null && result.Status == NodeStatus.Failed)
            {
                BothFail[golden.Id] = result.Message ?? "";
            }
            result.Dispose();
        }
    }

    public void Dispose()
    {
        try
        {
            Directory.Delete(_folder, recursive: true);
        }
        catch (IOException)
        {
            // Temporary files: left for the system's cleanup when something still holds them.
        }
    }

    // ---- the app's side ----

    /// <summary>What the app computed for a case: its outputs in port order, or why it failed.</summary>
    private sealed class AppResult : IDisposable
    {
        public NodeStatus Status { get; init; }
        public string? Message { get; init; }
        public List<object?> Outputs { get; } = new();
        public Type NodeType { get; init; } = typeof(Node);

        public void Dispose()
        {
            foreach (Mat mat in Outputs.OfType<Mat>())
            {
                mat.Dispose();
            }
        }
    }

    private static AppResult Prepare(GoldenCase golden, string folder, Samples samples)
    {
        var graph = new Graph();
        Node node = graph.AddNode(golden.Create());
        int inputIndex = 0;
        var own = new List<Mat>();
        foreach (PortDefinition input in node.Inputs)
        {
            if (golden.Unconnected?.Contains(input.Id) == true)
            {
                continue; // not a parameter of the exported pipeline either: both sides start without it
            }
            Mat? special = golden.Input?.Invoke(input.Id);
            if (special is not null)
            {
                own.Add(special);
            }
            object value = special ?? (golden.MaskInput && input.Type == PortType.Image ? samples.Mask : samples.For(input));
            var source = graph.AddNode(new ConstantNode(input.Type, value));
            Assert.True(graph.Connect(source.Id, "out", node.Id, input.Id).IsSuccess);
            WriteValue(Path.Combine(folder, $"in_{inputIndex++}"), value);
        }

        PythonExportResult script = PythonExporter.Export(graph, graph, [node.Id], Registry,
            new PythonExportOptions { IncludeCommandLine = false });
        File.WriteAllText(Path.Combine(folder, "script.py"), script.Code);

        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);
        foreach (Mat mat in own)
        {
            mat.Dispose(); // the constant nodes copied them
        }
        NodeOutcome outcome = cache.GetOutcome(node.Id)!;
        var result = new AppResult { Status = outcome.Status, Message = outcome.Message, NodeType = node.GetType() };
        foreach (PortDefinition port in node.Outputs)
        {
            result.Outputs.Add(port.Type switch
            {
                PortType.Number => cache.GetNumber(node.Id, port.Id),
                PortType.Table => cache.GetTable(node.Id, port.Id),
                _ => cache.GetImage(node.Id, port.Id)?.Clone() // the cache is disposed below
            });
        }
        return result;
    }

    // ---- comparing ----

    private static string? Compare(GoldenCase golden, string folder, AppResult app)
    {
        string output = Path.Combine(folder, "out");
        string error = Path.Combine(output, "error.txt");
        bool pythonFailed = File.Exists(error);
        if (app.Status == NodeStatus.Failed)
        {
            return pythonFailed ? null : $"The app fails ({app.Message}), but the script runs without an error.";
        }
        if (pythonFailed)
        {
            return $"The script fails, the app does not:\n{LastLines(File.ReadAllText(error), 6)}";
        }

        bool mayDiffer = PythonExporter.MayDiffer.ContainsKey(app.NodeType);
        var problems = new StringBuilder();
        for (int i = 0; i < app.Outputs.Count; i++)
        {
            string? problem = CompareOutput(app.Outputs[i], Path.Combine(output, i.ToString()), mayDiffer);
            if (problem is not null)
            {
                problems.AppendLine($"output {i}: {problem}");
            }
        }
        return problems.Length == 0 ? null : problems.ToString().TrimEnd();
    }

    private static string? CompareOutput(object? expected, string path, bool mayDiffer)
    {
        if (expected is null)
        {
            return File.Exists(path + ".none") ? null : "the app has no value, the script has one";
        }
        switch (expected)
        {
            case Mat image:
                if (!File.Exists(path + ".bin"))
                {
                    return "the script gives no image";
                }
                using (Mat actual = ReadMat(path + ".bin"))
                {
                    return CompareImages(image, actual, mayDiffer);
                }
            case double number:
                if (!File.Exists(path + ".num"))
                {
                    return "the script gives no number";
                }
                double value = double.Parse(File.ReadAllText(path + ".num"), System.Globalization.CultureInfo.InvariantCulture);
                return Close(number, value) ? null : $"number {value:R} instead of {number:R}";
            case MeasurementTable table:
                if (!File.Exists(path + ".json"))
                {
                    return "the script gives no table";
                }
                TableJson actualTable = JsonSerializer.Deserialize<TableJson>(File.ReadAllText(path + ".json"), Json)!;
                return CompareTables(table, actualTable);
            default:
                return $"unexpected value {expected.GetType().Name}";
        }
    }

    private static string? CompareImages(Mat expected, Mat actual, bool mayDiffer)
    {
        if (expected.Size() != actual.Size() || expected.Type() != actual.Type())
        {
            return $"image {actual.Width} x {actual.Height} {actual.Type()} instead of {expected.Width} x {expected.Height} {expected.Type()}";
        }
        using var difference = new Mat();
        if (expected.Type() == MatType.CV_32SC1)
        {
            Cv2.Compare(expected, actual, difference, CmpTypes.NE);
            int different = Cv2.CountNonZero(difference);
            return different == 0 ? null : $"{different} label pixels differ";
        }
        Cv2.Absdiff(expected, actual, difference);
        using Mat flat = difference.Reshape(1);
        int count = Cv2.CountNonZero(flat);
        if (count == 0)
        {
            return null;
        }
        Cv2.MinMaxLoc(flat, out double _, out double largest);
        double share = (double)count / flat.Total();
        // A node marked "may differ" is allowed small differences; a gross error still fails.
        if (mayDiffer && largest <= 2 && share <= 0.02)
        {
            return null;
        }
        return $"{count} values differ ({share:P2}), by up to {largest}";
    }

    private static string? CompareTables(MeasurementTable expected, TableJson actual)
    {
        if (!expected.Columns.SequenceEqual(actual.Columns))
        {
            return $"columns [{string.Join(", ", actual.Columns)}] instead of [{string.Join(", ", expected.Columns)}]";
        }
        if (expected.Rows.Count != actual.Rows.Count)
        {
            return $"{actual.Rows.Count} rows instead of {expected.Rows.Count}";
        }
        for (int r = 0; r < expected.Rows.Count; r++)
        {
            for (int c = 0; c < expected.Columns.Count; c++)
            {
                if (!Close(expected.Rows[r][c], actual.Rows[r][c]))
                {
                    return $"row {r}, '{expected.Columns[c]}': {actual.Rows[r][c]:R} instead of {expected.Rows[r][c]:R}";
                }
            }
        }
        return null;
    }

    // Numbers: the same up to the last digits (both sides run the same OpenCV; only float printing could differ).
    private static bool Close(double a, double b) =>
        (double.IsNaN(a) && double.IsNaN(b)) || a == b || Math.Abs(a - b) <= 1e-9 * Math.Max(1, Math.Abs(a));

    private static string LastLines(string text, int count) =>
        string.Join("\n", text.TrimEnd().Split('\n').TakeLast(count));

    private sealed record TableJson(List<string> Columns, List<List<double>> Rows);

    // ---- files shared with Python: raw images, numbers, tables ----

    private static void WriteValue(string path, object value)
    {
        switch (value)
        {
            case Mat mat:
                WriteMat(path + ".bin", mat);
                break;
            case double number:
                File.WriteAllText(path + ".num", number.ToString("R", System.Globalization.CultureInfo.InvariantCulture));
                break;
            case MeasurementTable table:
                File.WriteAllText(path + ".json", JsonSerializer.Serialize(
                    new TableJson(table.Columns.ToList(), table.Rows.Select(r => r.ToList()).ToList()), Json));
                break;
        }
    }

    // Header: rows, columns, channels, element type (0 = uint8, 1 = int32); then the pixels, row by row.
    private static void WriteMat(string path, Mat mat)
    {
        using Mat continuous = mat.Clone();
        int code = continuous.Depth() == MatType.CV_32S ? 1 : 0;
        var bytes = new byte[continuous.Total() * continuous.ElemSize()];
        Marshal.Copy(continuous.Data, bytes, 0, bytes.Length);
        using var file = new BinaryWriter(File.Create(path));
        file.Write(continuous.Rows);
        file.Write(continuous.Cols);
        file.Write(continuous.Channels());
        file.Write(code);
        file.Write(bytes);
    }

    private static Mat ReadMat(string path)
    {
        using var file = new BinaryReader(File.OpenRead(path));
        int rows = file.ReadInt32(), cols = file.ReadInt32(), channels = file.ReadInt32(), code = file.ReadInt32();
        MatType type = code switch
        {
            0 => MatType.MakeType(MatType.CV_8U, channels),
            1 => MatType.MakeType(MatType.CV_32S, channels),
            _ => MatType.MakeType(MatType.CV_32F, channels)
        };
        var mat = new Mat(rows, cols, type);
        byte[] bytes = file.ReadBytes((int)(mat.Total() * mat.ElemSize()));
        Marshal.Copy(bytes, 0, mat.Data, bytes.Length);
        return mat;
    }

    private const string Harness = """
        import importlib.util
        import json
        import sys
        import traceback
        from collections import namedtuple
        from pathlib import Path

        import numpy as np

        Table = namedtuple("Table", ["columns", "rows"])
        TYPES = {0: np.uint8, 1: np.int32, 2: np.float32}
        CODES = {np.dtype(np.uint8): 0, np.dtype(np.int32): 1, np.dtype(np.float32): 2}


        def read_mat(path):
            raw = path.read_bytes()
            rows, cols, channels, code = (int(v) for v in np.frombuffer(raw[:16], dtype=np.int32))
            data = np.frombuffer(raw[16:], dtype=TYPES[code])
            return data.reshape((rows, cols) if channels == 1 else (rows, cols, channels)).copy()


        def write_mat(path, array):
            array = np.ascontiguousarray(array)
            channels = 1 if array.ndim == 2 else array.shape[2]
            header = np.array([array.shape[0], array.shape[1], channels, CODES[array.dtype]], dtype=np.int32)
            path.write_bytes(header.tobytes() + array.tobytes())


        def read_input(path):
            if path.suffix == ".bin":
                return read_mat(path)
            if path.suffix == ".num":
                return float(path.read_text())
            table = json.loads(path.read_text())
            return Table(table["Columns"], table["Rows"])


        for case in sorted(p for p in Path(sys.argv[1]).iterdir() if p.is_dir()):
            out = case / "out"
            out.mkdir(exist_ok=True)
            try:
                spec = importlib.util.spec_from_file_location("golden_" + case.name, case / "script.py")
                module = importlib.util.module_from_spec(spec)
                spec.loader.exec_module(module)
                inputs = [read_input(p) for p in sorted(case.glob("in_*"))]
                results = module.pipeline(*inputs)
                results.pop("dataset", None)  # the Dataset node's inputs for the data set writer, not one of its outputs
                for i, value in enumerate(results.values()):
                    if value is None:
                        (out / f"{i}.none").write_text("")
                    elif isinstance(value, np.ndarray):
                        write_mat(out / f"{i}.bin", value)
                    elif hasattr(value, "columns"):
                        rows = [[float(v) for v in row] for row in value.rows]
                        (out / f"{i}.json").write_text(json.dumps({"Columns": list(value.columns), "Rows": rows}))
                    else:
                        (out / f"{i}.num").write_text(repr(float(value)))
            except Exception:
                (out / "error.txt").write_text(traceback.format_exc())
        """;
}

/// <summary>A constant input for a golden case (a fresh copy per evaluation: the cache owns what it gets).</summary>
internal sealed class ConstantNode : Node
{
    private readonly object _value;

    public ConstantNode(PortType type, object value)
    {
        _value = value;
        AddOutput("out", "Value", type);
    }

    protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        switch (_value)
        {
            case Mat mat:
                mat.CopyTo(outputs.CreateImage("out"));
                break;
            case double number:
                outputs.SetNumber("out", number);
                break;
            case MeasurementTable table:
                outputs.SetTable("out", table);
                break;
        }
    }
}

/// <summary>
/// The inputs of the golden cases: a 64 x 48 colour picture with shapes (a disc, a box, a ring with a hole, a line,
/// a speck), its gray version, a mask of the shapes, their labels, a template cut out of the picture, a table of
/// object features.
/// </summary>
internal sealed class Samples : IDisposable
{
    private Mat _image = null!, _gray = null!, _mask = null!, _labels = null!, _template = null!;
    private MeasurementTable _table = null!;

    public static Samples Create()
    {
        var image = new Mat(48, 64, MatType.CV_8UC3);
        for (int y = 0; y < 48; y++)
        {
            for (int x = 0; x < 64; x++)
            {
                image.Set(y, x, new Vec3b((byte)(30 + x * 2), (byte)(40 + y * 3), (byte)(90 + (x + y) % 37)));
            }
        }
        Cv2.Circle(image, new Point(20, 20), 10, new Scalar(200, 180, 40), -1);
        Cv2.Rectangle(image, new Rect(38, 6, 20, 14), new Scalar(30, 200, 220), -1);
        Cv2.Circle(image, new Point(46, 34), 8, new Scalar(90, 30, 230), 3);
        Cv2.Line(image, new Point(4, 44), new Point(60, 28), new Scalar(250, 250, 250), 2);

        var mask = new Mat(48, 64, MatType.CV_8UC1, Scalar.All(0));
        Cv2.Circle(mask, new Point(20, 20), 10, Scalar.All(255), -1);
        Cv2.Rectangle(mask, new Rect(38, 6, 20, 14), Scalar.All(255), -1);
        Cv2.Circle(mask, new Point(46, 34), 8, Scalar.All(255), 3); // a ring: an object with a hole
        Cv2.Rectangle(mask, new Rect(3, 3, 2, 2), Scalar.All(255), -1); // a speck

        var samples = new Samples
        {
            _image = image,
            _gray = image.CvtColor(ColorConversionCodes.BGR2GRAY),
            _mask = mask,
            _labels = new Mat(),
            _template = new Mat(image, new Rect(10, 10, 20, 16)).Clone()
        };
        Cv2.ConnectedComponents(mask, samples._labels, PixelConnectivity.Connectivity8, MatType.CV_32S);
        samples._table = ObjectFeatures.Measure(samples._labels, huMoments: false);
        return samples;
    }

    public Mat Mask => _mask;

    public object For(PortDefinition input) => input.Id == TemplateMatchNode.TemplatePort ? _template : input.Type switch
    {
        PortType.Image => _image,
        PortType.GrayImage => _gray,
        PortType.BinaryMask => _mask,
        PortType.Labels => _labels,
        PortType.Number => 3.0,
        _ => _table
    };

    public void Dispose()
    {
        _image.Dispose();
        _gray.Dispose();
        _mask.Dispose();
        _labels.Dispose();
        _template.Dispose();
    }
}
