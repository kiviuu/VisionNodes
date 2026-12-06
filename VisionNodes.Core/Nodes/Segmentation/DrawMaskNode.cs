using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Segmentation;

[Node("segmentation.draw-mask", "Draw mask", Category = "Segmentation",
    Description = "A mask painted by hand right on the image: drag to paint, Ctrl+drag to erase - what to inpaint, a region to measure, or what a threshold missed.")]
[PickOnImage(PickShape.Strokes, nameof(Strokes), nameof(BrushRadius))]
public sealed class DrawMaskNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public DrawMaskNode()
    {
        // The image only gives the mask its size - and is what the user paints on in the preview.
        AddInput(InputPort, "Image", PortType.Image);
        AddOutput(OutputPort, "Mask", PortType.BinaryMask);
    }

    [Param("Brush radius", Min = 1, Max = 200, Description = "Radius in image pixels of the NEXT strokes (each stroke keeps the radius it was painted with). The circle under the mouse shows it.")]
    public int BrushRadius { get => _brushRadius; set => SetParameter(ref _brushRadius, value); }
    private int _brushRadius = 10;

    [Param("Strokes", Description = "What was painted, one entry per drag: + paint or - erase, the radius, then the points. Painted on the preview rather than typed; the reset arrow clears them, Ctrl+Z takes back the last stroke.")]
    public string Strokes { get => _strokes; set => SetParameter(ref _strokes, value ?? ""); }
    private string _strokes = "";

    [Param("Invert", Description = "White everywhere except where painted - e.g. paint what to keep out.")]
    public bool Invert { get => _invert; set => SetParameter(ref _invert, value); }
    private bool _invert;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        IReadOnlyList<MaskStroke> strokes = MaskStrokes.Parse(Strokes); // a typing mistake: the node reports it
        Mat image = inputs.GetImage(InputPort);

        Mat mask = outputs.CreateImage(OutputPort);
        mask.Create(image.Size(), MatType.CV_8UC1);
        mask.SetTo(Scalar.All(0));
        MaskStrokes.Draw(mask, strokes);
        if (Invert)
        {
            Cv2.BitwiseNot(mask, mask);
        }
    }
}
