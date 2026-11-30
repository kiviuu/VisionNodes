using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>
/// The result of the pipeline: whatever is connected here is "the output" - shown in the editor's
/// preview when no node is selected, and (later) what the batch pipeline saves for every image.
/// </summary>
/// <remarks>
/// <para>
/// It computes nothing and has no outputs: the image it represents is simply the output of the node
/// wired into it. Consumers look the value up through the graph (the connection feeding this input),
/// so no copy of a possibly large image is made.
/// </para>
/// <para>
/// "Exactly one, cannot be deleted" is an EDITOR rule (the editor creates it and refuses to delete
/// it). The graph itself allows any number, which keeps the door open for pipelines with several
/// named outputs later (e.g. a mask and a measurement image).
/// </para>
/// <para>
/// Input type Image accepts gray images and masks too (BinaryMask -> GrayImage -> Image); a label
/// map must go through "Colorize labels" first.
/// </para>
/// </remarks>
[Node("io.output", "Output", Category = "Input/Output",
    Description = "The pipeline result: shown in the preview when nothing is selected.")]
public sealed class OutputNode : Node
{
    public const string InputPort = "in";

    public OutputNode() => AddInput(InputPort, "Image", PortType.Image);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        // Nothing to compute. Being evaluated still matters: the node gets the status Succeeded
        // when its input has a value and Skipped when it is not connected - visible on the canvas.
    }
}
