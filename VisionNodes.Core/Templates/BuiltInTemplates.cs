using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Color;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Geometry;
using VisionNodes.Core.Nodes.Morphology;
using VisionNodes.Core.Nodes.Noise;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using VisionNodes.Core.Registry;
using VisionNodes.Core.Serialization;

namespace VisionNodes.Core.Templates;

/// <summary>The templates shipped with VisionNodes (read-only; the user's own live in UserTemplateStore).</summary>
/// <remarks>
/// Built in CODE rather than written as JSON files: node classes, parameter names and port ids are then
/// checked by the compiler, and every wire goes through Graph.Connect with its type check - a template that no
/// longer fits the nodes breaks the build or a test, not the user's project. The result is the same
/// PipelineTemplate a user template is, so inserting does not care where a template came from.
/// None of them starts with Load image: a template is inserted NEXT TO an existing pipeline, and its first
/// input is connected to whatever image the user has.
/// </remarks>
public static class BuiltInTemplates
{
    public static IReadOnlyList<PipelineTemplate> Create(NodeRegistry registry)
    {
        ArgumentNullException.ThrowIfNull(registry);
        return
        [
            SharpenPhoto(registry),
            ForegroundObject(registry),
            FireCandidates(registry),
            MeasureObjects(registry),
            DenoisingComparison(registry),
            RemoveHair(registry),
            LesionOutline(registry)
        ];
    }

    private static PipelineTemplate SharpenPhoto(NodeRegistry registry)
    {
        var b = new Builder(registry);
        var denoise = b.Add(new NonLocalMeansNode { Strength = 7, ColourStrength = 7 }, 0);
        var sharpen = b.Add(new SharpenNode { Amount = 1, Radius = 1.5, Threshold = 4 }, 1);
        b.Connect(denoise, NonLocalMeansNode.OutputPort, sharpen, SharpenNode.InputPort);
        return b.Build("Sharpen a photo",
            "Denoise first (so the noise is not sharpened), then unsharp mask. Connect a photo to Denoise.");
    }

    private static PipelineTemplate ForegroundObject(NodeRegistry registry)
    {
        var b = new Builder(registry);
        var saliency = b.Add(new SaliencyNode { Method = SaliencyMethod.FineGrained }, 0);
        var open = b.Add(new MorphologyNode { Operation = MorphologyOperation.Open, Radius = 2 }, 1);
        var fill = b.Add(new FillHolesNode(), 2);
        var clean = b.Add(new RemoveSmallObjectsNode { MinimumArea = 500 }, 3);
        b.Connect(saliency, SaliencyNode.MaskPort, open, MorphologyNode.InputPort);
        b.Connect(open, MorphologyNode.OutputPort, fill, FillHolesNode.InputPort);
        b.Connect(fill, FillHolesNode.OutputPort, clean, RemoveSmallObjectsNode.InputPort);
        return b.Build("Foreground object (saliency)",
            "Finds what stands out, without any threshold: saliency mask, opened, holes filled, specks removed.");
    }

    private static PipelineTemplate FireCandidates(NodeRegistry registry)
    {
        var b = new Builder(registry);
        // A simple colour rule for flames in YCrCb (channels Y, Cr, Cb): bright, strongly red (high Cr), little
        // blue (low Cb). Rough - sunsets and orange objects pass too: candidates to check, not detections.
        var colour = b.Add(new ColorThresholdNode
        {
            Space = ColorSpace.YCrCb,
            Min1 = 100, Max1 = 255,
            Min2 = 150, Max2 = 255,
            Min3 = 0, Max3 = 120
        }, 0);
        var close = b.Add(new MorphologyNode { Operation = MorphologyOperation.Close, Radius = 3 }, 1);
        var clean = b.Add(new RemoveSmallObjectsNode { MinimumArea = 200 }, 2);
        var labels = b.Add(new ConnectedComponentsNode(), 3);
        var features = b.Add(new ObjectFeaturesNode(), 4);
        b.Connect(colour, ColorThresholdNode.OutputPort, close, MorphologyNode.InputPort);
        b.Connect(close, MorphologyNode.OutputPort, clean, RemoveSmallObjectsNode.InputPort);
        b.Connect(clean, RemoveSmallObjectsNode.OutputPort, labels, ConnectedComponentsNode.InputPort);
        b.Connect(labels, ConnectedComponentsNode.LabelsPort, features, ObjectFeaturesNode.InputPort);
        return b.Build("Fire candidates (colour rule)",
            "Bright, red-yellow areas (a YCrCb colour rule), cleaned up and measured. Rough: check the candidates.");
    }

    private static PipelineTemplate MeasureObjects(NodeRegistry registry)
    {
        var b = new Builder(registry);
        var gray = b.Add(new GrayscaleNode(), 0);
        var blur = b.Add(new GaussianBlurNode { Sigma = 1.5 }, 1);
        var otsu = b.Add(new OtsuThresholdNode(), 2);
        var open = b.Add(new MorphologyNode { Operation = MorphologyOperation.Open, Radius = 1 }, 3);
        var fill = b.Add(new FillHolesNode(), 4);
        var labels = b.Add(new ConnectedComponentsNode(), 5);
        var features = b.Add(new ObjectFeaturesNode(), 6);
        b.Connect(gray, GrayscaleNode.OutputPort, blur, GaussianBlurNode.InputPort);
        b.Connect(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        b.Connect(otsu, ThresholdNodeBase.MaskPort, open, MorphologyNode.InputPort);
        b.Connect(open, MorphologyNode.OutputPort, fill, FillHolesNode.InputPort);
        b.Connect(fill, FillHolesNode.OutputPort, labels, ConnectedComponentsNode.InputPort);
        b.Connect(labels, ConnectedComponentsNode.LabelsPort, features, ObjectFeaturesNode.InputPort);
        return b.Build("Measure objects (Otsu)",
            "The classic: gray, blur, Otsu threshold, clean the mask, label and measure every object. (Objects must be brighter than the background - else add Invert.)");
    }

    private static PipelineTemplate DenoisingComparison(NodeRegistry registry)
    {
        var b = new Builder(registry);
        var noise = b.Add(new AddNoiseNode { Kind = NoiseKind.Gaussian, Sigma = 20 }, 0, 1);
        var nonLocal = b.Add(new NonLocalMeansNode { Strength = 20, ColourStrength = 20 }, 1, 0);
        var bilateral = b.Add(new BilateralFilterNode(), 1, 1);
        var gaussian = b.Add(new GaussianBlurNode { Sigma = 1.5 }, 1, 2);
        var median = b.Add(new MedianBlurNode { Radius = 2 }, 1, 3);
        b.Connect(noise, AddNoiseNode.OutputPort, nonLocal, NonLocalMeansNode.InputPort);
        b.Connect(noise, AddNoiseNode.OutputPort, bilateral, BilateralFilterNode.InputPort);
        b.Connect(noise, AddNoiseNode.OutputPort, gaussian, GaussianBlurNode.InputPort);
        b.Connect(noise, AddNoiseNode.OutputPort, median, MedianBlurNode.InputPort);
        return b.Build("Denoising comparison",
            "Adds Gaussian noise, then four ways to remove it side by side - select each to compare edges and flat areas.");
    }

    private static PipelineTemplate RemoveHair(NodeRegistry registry)
    {
        var b = new Builder(registry);
        // Hairs are thin dark lines: a black-hat (closing - image) with an element wider than a hair (17 px) keeps
        // exactly them - a lesion or a shadow wider than the element stays out. Thresholded, widened by a pixel
        // (the hair's soft edge), and filled in from the surroundings (the DullRazor idea, with OpenCV's inpainting).
        var gray = b.Add(new GrayscaleNode(), 0);
        var blackHat = b.Add(new MorphologyNode { Operation = MorphologyOperation.BlackHat, Radius = 8 }, 1);
        var threshold = b.Add(new FixedThresholdNode { Threshold = 15 }, 2);
        var widen = b.Add(new MorphologyNode { Operation = MorphologyOperation.Dilate, Radius = 1 }, 3);
        var inpaint = b.Add(new InpaintNode { Method = InpaintAlgorithm.Telea, Radius = 5 }, 4);
        b.Connect(gray, GrayscaleNode.OutputPort, blackHat, MorphologyNode.InputPort);
        b.Connect(blackHat, MorphologyNode.OutputPort, threshold, ThresholdNodeBase.InputPort);
        b.Connect(threshold, ThresholdNodeBase.MaskPort, widen, MorphologyNode.InputPort);
        b.Connect(widen, MorphologyNode.OutputPort, inpaint, InpaintNode.MaskPort);
        return b.Build("Remove hair (skin photos)",
            "Finds thin dark lines (hairs) with a black-hat and fills them in from their surroundings, before segmenting a skin lesion. " +
            "Connect the photo to Grayscale AND to Inpaint's Image. Thicker hair: raise the black-hat's radius; more texture caught: raise the threshold.");
    }

    private static PipelineTemplate LesionOutline(NodeRegistry registry)
    {
        var b = new Builder(registry);
        // Tried on 15 ISIC 2018 photos with their masks (mean Dice): Otsu on gray 0.54 - the lighting's gradient
        // splits the skin - on saturation 0.70; GrabCut 0.60; Chan-Vese from the box on saturation 0.67; the snake from
        // the Otsu start 0.67 (better on some photos, worse on others); Chan-Vese FROM the Otsu start changes nothing
        // (Otsu already minimizes the same two-class variance). Hence three different methods side by side to compare,
        // not a chain that pretends to improve.

        // Row 0, the photo cleaned: to about 640 pixels (every radius below is in pixels, and a level set on a 12 MP
        // photo would take minutes), hairs removed (as in RemoveHair), a median blur against the skin's texture.
        var resize = b.Add(new ResizeNode { Mode = ResizeMode.FitInside, Width = 640, Height = 640, Interpolation = ResizeInterpolation.Area }, 0);
        var hairGray = b.Add(new GrayscaleNode(), 1);
        var blackHat = b.Add(new MorphologyNode { Operation = MorphologyOperation.BlackHat, Radius = 8 }, 2);
        var hairMask = b.Add(new FixedThresholdNode { Threshold = 15 }, 3);
        var widen = b.Add(new MorphologyNode { Operation = MorphologyOperation.Dilate, Radius = 1 }, 4);
        var inpaint = b.Add(new InpaintNode { Method = InpaintAlgorithm.Telea, Radius = 5 }, 5);
        var median = b.Add(new MedianBlurNode { Radius = 2 }, 6);
        b.Connect(resize, ResizeNode.OutputPort, hairGray, GrayscaleNode.InputPort);
        b.Connect(resize, ResizeNode.OutputPort, inpaint, InpaintNode.ImagePort);
        b.Connect(hairGray, GrayscaleNode.OutputPort, blackHat, MorphologyNode.InputPort);
        b.Connect(blackHat, MorphologyNode.OutputPort, hairMask, ThresholdNodeBase.InputPort);
        b.Connect(hairMask, ThresholdNodeBase.MaskPort, widen, MorphologyNode.InputPort);
        b.Connect(widen, MorphologyNode.OutputPort, inpaint, InpaintNode.MaskPort);
        b.Connect(inpaint, InpaintNode.OutputPort, median, MedianBlurNode.InputPort);

        // Row 1, the classic segmentation on the SATURATION: a lesion is more saturated than skin, and saturation
        // hardly changes with the lighting. Otsu, holes filled, the edge smoothed - then only the object nearest to
        // the middle: the photo shows ONE lesion, put in the middle by whoever took it, and the rest are specks and
        // patches of saturated skin, often at the photo's edges (redness, a darker corner). On the 15 photos this
        // alone took Otsu from 0.70 to 0.76 mean Dice. Not "drop what touches the border": lesions touch it, or merge
        // with a stain there.
        var hsv = b.Add(new ColorSpaceNode { Space = ColorSpace.Hsv, Direction = ColorDirection.ToSpace }, 1, 1);
        var split = b.Add(new SplitChannelsNode(), 2, 1);
        var blur = b.Add(new GaussianBlurNode { Sigma = 2 }, 3, 1);
        var otsu = b.Add(new OtsuThresholdNode(), 4, 1);
        var fill = b.Add(new FillHolesNode(), 5, 1);
        var open = b.Add(new MorphologyNode { Operation = MorphologyOperation.Open, Radius = 3 }, 6, 1);
        var otsuObjects = b.Add(new ConnectedComponentsNode(), 7, 1);
        var otsuLesion = b.Add(new SelectLabelsNode { Selection = LabelSelection.NearestToCentre }, 8, 1);
        b.Connect(median, MedianBlurNode.OutputPort, hsv, ColorSpaceNode.InputPort);
        b.Connect(hsv, ColorSpaceNode.OutputPort, split, SplitChannelsNode.InputPort);
        b.Connect(split, SplitChannelsNode.OutputPorts[1], blur, GaussianBlurNode.InputPort);
        b.Connect(blur, GaussianBlurNode.OutputPort, otsu, ThresholdNodeBase.InputPort);
        b.Connect(otsu, ThresholdNodeBase.MaskPort, fill, FillHolesNode.InputPort);
        b.Connect(fill, FillHolesNode.OutputPort, open, MorphologyNode.InputPort);
        b.Connect(open, MorphologyNode.OutputPort, otsuObjects, ConnectedComponentsNode.InputPort);
        b.Connect(otsuObjects, ConnectedComponentsNode.LabelsPort, otsuLesion, SelectLabelsNode.InputPort);

        // The snake refines that object into one smooth outline (a small alpha: the lesions' soft edges pull weakly,
        // a larger one shrinks it).
        var snake = b.Add(new ActiveContourNode { Alpha = 0.001, Sigma = 3 }, 9);
        b.Connect(median, MedianBlurNode.OutputPort, snake, ActiveContourNode.InputPort);
        b.Connect(otsuLesion, SelectLabelsNode.OutputPort, snake, ActiveContourNode.StartPort);

        // Row 2: Chan-Vese on the saturation from the box (the middle of the photo) - no threshold at all; it splits
        // the photo into two classes, so it keeps the stains too: again only the object nearest to the middle.
        var levelSet = b.Add(new LevelSetNode { Smoothing = 3, Iterations = 300 }, 3, 2);
        var levelSetObjects = b.Add(new ConnectedComponentsNode(), 4, 2);
        var levelSetLesion = b.Add(new SelectLabelsNode { Selection = LabelSelection.NearestToCentre }, 5, 2);
        b.Connect(split, SplitChannelsNode.OutputPorts[1], levelSet, LevelSetNode.InputPort);
        b.Connect(levelSet, LevelSetNode.MaskPort, levelSetObjects, ConnectedComponentsNode.InputPort);
        b.Connect(levelSetObjects, ConnectedComponentsNode.LabelsPort, levelSetLesion, SelectLabelsNode.InputPort);
        return b.Build("Skin lesion outline (active contours)",
            "Three ways to outline a skin lesion side by side: Otsu on the saturation, a snake refining it, a Chan-Vese level set from the middle - " +
            "each keeping only the object nearest to the middle of the photo. Connect the photo to Resize. " +
            "To score them: Ground truth -> Resize (the same 640) -> Connected components, and Evaluate segmentation per result.");
    }

    /// <summary>Builds one template: nodes on a grid of columns and rows, wires checked by the graph.</summary>
    private sealed class Builder(NodeRegistry registry)
    {
        // Grid spacing and the space one node is assumed to take (the frame must fit around it). A node is at
        // most about 220 x 300 with a thumbnail; the frame being a bit too big is fine, too small is not.
        private const double ColumnStep = 260, RowStep = 320, NodeWidth = 230, NodeHeight = 300;

        private readonly Graph _graph = new();
        private readonly Dictionary<Guid, NodePosition> _positions = new();

        public T Add<T>(T node, int column, int row = 0) where T : Node
        {
            _graph.AddNode(node);
            _positions[node.Id] = new NodePosition(column * ColumnStep, row * RowStep);
            return node;
        }

        public void Connect(Node from, string output, Node to, string input)
        {
            ConnectResult result = _graph.Connect(from.Id, output, to.Id, input);
            if (!result.IsSuccess)
            {
                throw new InvalidOperationException($"Built-in template wiring is wrong ({from.GetType().Name} -> {to.GetType().Name}): {result.Message}");
            }
        }

        public PipelineTemplate Build(string name, string description)
        {
            GraphDocument graph = GraphSerializer.ToDocument(_graph, registry, projectDirectory: null, _positions);
            double width = _positions.Values.Max(p => p.X) + NodeWidth;
            double height = _positions.Values.Max(p => p.Y) + NodeHeight;
            return new PipelineTemplate(name, description, graph, width, height) { IsBuiltIn = true };
        }
    }
}
