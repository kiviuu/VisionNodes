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
    /// Added at the END on purpose: existing values keep their numbers.
    /// </summary>
    Bypassed
}

public sealed record NodeOutcome(NodeStatus Status, string? Message);

/// <summary>How much work one evaluation did. Mainly for tests, logs and a status bar.</summary>
public readonly record struct EvaluationStats(int Computed, int Reused);
