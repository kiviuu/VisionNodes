using System.ComponentModel;
using OpenCvSharp;
using OpenCvSharp.Saliency;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

/// <summary>How the saliency map is computed (OpenCV's saliency module, static image methods).</summary>
public enum SaliencyMethod
{
    [Description("At full resolution: compares every pixel with its surroundings at several scales (centre vs. surround). Whole objects, sharp borders.")]
    FineGrained,

    [Description("Fast and coarse: what is unexpected in the frequency spectrum, on a 64 x 64 copy. Often the BORDERS of objects rather than their flat inside; best on natural photos.")]
    SpectralResidual
}

[Node("segmentation.saliency", "Saliency", Category = "Segmentation",
    Description = "Finds what stands out in the image, with nothing to tune: a saliency map and a mask of the salient part (automatic foreground).")]
public sealed class SaliencyNode : Node
{
    public const string InputPort = "in";
    public const string MapPort = "map";
    public const string MaskPort = "mask";

    public SaliencyNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(MapPort, "Saliency", PortType.GrayImage);
        AddOutput(MaskPort, "Salient", PortType.BinaryMask);
    }

    [Param("Method")]
    public SaliencyMethod Method { get => _method; set => SetParameter(ref _method, value); }
    // Fine grained by default: it finds whole objects also on simple, flat images (where spectral residual
    // only marks their borders - see the tests).
    private SaliencyMethod _method = SaliencyMethod.FineGrained;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat input = inputs.GetImage(InputPort);
        Mat? converted = null; // both methods take gray or BGR; BGRA's transparency is ignored
        Mat image = input.Channels() == 4 ? InputMatching.WithChannels(input, 3, out converted) : input;
        using Mat? ownedImage = converted;

        using var raw = new Mat();
        bool computed = Method switch
        {
            SaliencyMethod.SpectralResidual => SpectralResidual(image, raw),
            SaliencyMethod.FineGrained => FineGrained(image, raw),
            _ => throw new ArgumentOutOfRangeException(nameof(Method), Method, null)
        };
        if (!computed || raw.Empty())
        {
            throw new InvalidOperationException("OpenCV could not compute the saliency map.");
        }

        // The raw maps have different types and ranges (Spectral residual: small floats, Fine grained: bytes).
        // Stretched to 0..255 both look alike, can be previewed and thresholded the same way.
        Mat map = outputs.CreateImage(MapPort);
        Cv2.Normalize(raw, map, 0, 255, NormTypes.MinMax, (int)MatType.CV_8U);
        if (map.Size() != input.Size()) // safety net: the result must match the input pixel for pixel
        {
            Cv2.Resize(map, map, input.Size(), 0, 0, InterpolationFlags.Linear);
        }

        // Mask: Otsu chooses the threshold between "salient" and "the rest" from the map's histogram - no
        // parameter, the same rule as the Otsu node. (OpenCV's own ComputeBinaryMap starts from a RANDOM
        // k-means, so the mask could differ from run to run.)
        Cv2.Threshold(map, outputs.CreateImage(MaskPort), 0, 255, ThresholdTypes.Binary | ThresholdTypes.Otsu);
    }

    // One algorithm object per evaluation: OpenCV algorithms keep internal state, so sharing one between
    // parallel batch workers would not be safe. They wrap native memory - hence "using".
    private static bool SpectralResidual(Mat image, Mat map)
    {
        using StaticSaliencySpectralResidual saliency = StaticSaliencySpectralResidual.Create();
        return saliency.ComputeSaliency(image, map);
    }

    private static bool FineGrained(Mat image, Mat map)
    {
        using StaticSaliencyFineGrained saliency = StaticSaliencyFineGrained.Create();
        return saliency.ComputeSaliency(image, map);
    }
}
