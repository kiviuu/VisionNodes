namespace VisionNodes.Core.Evaluation;

/// <summary>How a node ended in its latest evaluation.</summary>
public enum NodeStatus
{
    /// <summary>Evaluated, all outputs available.</summary>
    Succeeded,

    /// <summary>The node itself threw (bad parameter, missing file, OpenCV error, ...).</summary>
    Failed,

    /// <summary>Not evaluated: an input is not connected or an upstream node did not succeed.</summary>
    Skipped,

    /// <summary>
    /// Switched off by the user (Node.IsBypassed): not computed, its outputs pass the input data on unchanged.
    /// New values go at the end, so existing values keep their numbers.
    /// </summary>
    Bypassed
}

/// <param name="Message">
/// Failed / Skipped / Bypassed: why. Succeeded: usually null, else the node's note (NodeOutputs.Note, e.g. what a
/// Python node printed) - check the Status before treating a message as a problem.
/// </param>
public sealed record NodeOutcome(NodeStatus Status, string? Message);

/// <summary>One node in the profile of one evaluation (EvaluationReport.Timings).</summary>
/// <param name="ComputedNow">
/// True: computed in this run (Start / Duration / ThreadId are from now). False: its cached result was reused -
/// the values are from the run that computed it.
/// </param>
/// <param name="Start">When it started, counted from the start of the run that computed it.</param>
/// <param name="Duration">Zero for skipped and bypassed nodes (they compute nothing).</param>
/// <param name="ThreadId">The managed thread that computed it.</param>
/// <param name="OutputBytes">Image data of its results, held in the cache.</param>
public sealed record NodeTiming(Guid NodeId, NodeStatus Status, bool ComputedNow, TimeSpan Start, TimeSpan Duration,
    int ThreadId, long OutputBytes);

/// <summary>How much work one evaluation did. Mainly for tests, logs and a status bar.</summary>
public readonly record struct EvaluationStats(int Computed, int Reused);
