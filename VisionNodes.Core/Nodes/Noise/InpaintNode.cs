using System.ComponentModel;
using OpenCvSharp;
using CvXPhoto = OpenCvSharp.XPhoto.CvXPhoto;
using FsrTypes = OpenCvSharp.XPhoto.InpaintTypes;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Noise;

/// <summary>How <see cref="InpaintNode"/> fills the masked pixels.</summary>
public enum InpaintAlgorithm
{
    [Description("Telea (fast marching): fills from the edge of the hole inwards, every pixel from the known ones around it. Fast; best for thin scratches, text and small spots.")]
    Telea,

    [Description("Navier-Stokes: carries the edges that run into the hole on through it, like a fluid flow. Fast; lines crossing the hole stay a bit straighter than with Telea.")]
    NavierStokes,

    [Description("Frequency selective reconstruction, fast profile (xphoto): rebuilds the hole from the frequencies of the blocks around it - keeps texture, copes with larger holes. About a second for a 0.2 MP image; Radius is not used.")]
    FsrFast,

    [Description("The same, best-quality profile: noticeably better on big holes, but SLOW - 10-20 s for a 0.2 MP image, minutes for photos. Use Fast while adjusting, Best for the final run.")]
    FsrBest
}

[Node("noise.inpaint", "Inpaint", Category = "Noise",
    Description = "Fills the white pixels of the mask from their surroundings: removes scratches, dust, text, wires or whole objects.")]
public sealed class InpaintNode : Node
{
    public const string ImagePort = "image";
    public const string MaskPort = "mask";
    public const string OutputPort = "out";

    public InpaintNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        AddInput(MaskPort, "Mask", PortType.BinaryMask);
        // Follows the image, at most GrayImage: the filled pixels are blends, so a mask in gives a gray image.
        AddOutput(OutputPort, "Result", PortType.GrayImage, typeFrom: [ImagePort]);
    }

    [Param("Method")]
    public InpaintAlgorithm Method { get => _method; set => SetParameter(ref _method, value); }
    private InpaintAlgorithm _method = InpaintAlgorithm.Telea;

    [Param("Radius", Min = 1, Max = 30, Description = "Telea / Navier-Stokes: how far around a filled pixel the known ones are taken into account (pixels). 3-5 is usual; more = smoother, blurrier fill.")]
    public double Radius { get => _radius; set => SetParameter(ref _radius, value); }
    private double _radius = 3;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double radius = Radius;
        if (!(radius > 0)) // also rejects NaN
        {
            throw new ArgumentOutOfRangeException(nameof(Radius), radius, "Radius must be greater than 0.");
        }
        Mat image = inputs.GetImage(ImagePort);
        Mat mask = inputs.GetImage(MaskPort);
        InputMatching.RequireSameSize(image, "Image", mask, "Mask");

        // Both OpenCV functions take gray or BGR (8-bit); BGRA loses its transparency, gray stays gray.
        Mat source = InputMatching.WithChannels(image, image.Channels() == 1 ? 1 : 3, out Mat? converted);
        using Mat? ownedSource = converted;
        Mat output = outputs.CreateImage(OutputPort);

        switch (Method)
        {
            case InpaintAlgorithm.Telea:
            case InpaintAlgorithm.NavierStokes:
                // Changes only the masked pixels: every other pixel is copied as it is.
                Cv2.Inpaint(source, mask, output, radius,
                    Method == InpaintAlgorithm.Telea ? InpaintTypes.Telea : InpaintTypes.NS);
                break;
            case InpaintAlgorithm.FsrFast:
            case InpaintAlgorithm.FsrBest:
                InpaintFsr(source, mask, output, Method == InpaintAlgorithm.FsrBest
                    ? FsrTypes.FSR_BEST
                    : FsrTypes.FSR_FAST);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Method), Method, null);
        }
    }

    /// <summary>
    /// xphoto's frequency selective reconstruction, made to behave like cv::inpaint: its mask is the other way round
    /// (white = KNOWN pixels), its destination must be allocated beforehand (a Mat&amp;, not an OutputArray - the
    /// Python binding fills a given array in place), and it rebuilds the whole image blockwise in floating point, so
    /// the known pixels come back changed by +-1. Only the masked pixels are taken from its result.
    /// Mirrored by the exported script (PythonHelpers: _inpaint).
    /// </summary>
    private static void InpaintFsr(Mat source, Mat mask, Mat output, FsrTypes algorithm)
    {
        using var known = new Mat();
        Cv2.BitwiseNot(mask, known);
        using var rebuilt = new Mat(source.Size(), source.Type(), Scalar.All(0));
        CvXPhoto.Inpaint(source, known, rebuilt, algorithm);

        source.CopyTo(output);
        rebuilt.CopyTo(output, mask);
    }
}
