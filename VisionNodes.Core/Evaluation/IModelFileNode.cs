namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Implemented by nodes that run a model file (the YOLO nodes): a run can check the file once, before it starts.
/// </summary>
/// <remarks>
/// Without a model such a node fails on every item - in a batch run of thousands of pictures, thousands of the same
/// error. The batch window says it once instead, before the run (see BatchPlan.Warnings). A contract test checks that
/// every node with a model-file parameter implements this.
/// </remarks>
public interface IModelFileNode
{
    /// <summary>Full path of the model file; null or empty = none chosen.</summary>
    string? ModelPath { get; }
}
