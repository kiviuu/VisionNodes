using System.Globalization;

namespace VisionNodes.Core.Training;

/// <summary>What the epochs so far say about the training.</summary>
public enum TrainingFinding
{
    /// <summary>The training error hardly falls: the model does not pick up the task.</summary>
    NotLearning,

    /// <summary>Validation gets worse (or stops improving) while the training error keeps falling.</summary>
    Overfitting,

    /// <summary>No improvement for many epochs, without signs of overfitting: more epochs will not help.</summary>
    Plateau,

    /// <summary>At the end the model was still getting better: more epochs would likely help.</summary>
    StillImproving,

    /// <summary>The run ended before its last epoch (Patience): not a problem, said for clarity.</summary>
    StoppedEarly
}

/// <param name="Warning">Worth acting on (shown as a warning), not only information.</param>
public sealed record TrainingHint(TrainingFinding Finding, string Text, bool Warning);

/// <summary>
/// Hints about under- and overfitting from the numbers of the finished epochs - the same curves one would read in
/// Ultralytics' results.png, put into words.
/// </summary>
/// <remarks>
/// <para>
/// Rules of thumb, not proof: the validation numbers of a small data set jump from epoch to epoch, so every curve is
/// smoothed (a trailing mean over 3 or 5 epochs) and nothing is said before <see cref="MinEpochs"/> epochs.
/// </para>
/// <para>
/// The quality is mAP50-95 (boxes, or masks for segmentation) or Top-1 for classification - what Ultralytics mostly
/// picks best.pt by. The losses are the sums of all "train/..._loss" and "val/..._loss" numbers of an epoch, so the
/// same rule works for every task.
/// </para>
/// </remarks>
public static class TrainingDiagnosis
{
    /// <summary>Fewer epochs say too little.</summary>
    public const int MinEpochs = 8;

    /// <summary>The validation number the hints talk about, as Ultralytics names it.</summary>
    public static string QualityMetric(YoloTask task) => task switch
    {
        YoloTask.Classify => "metrics/accuracy_top1",
        YoloTask.Segment => "metrics/mAP50-95(M)",
        _ => "metrics/mAP50-95(B)"
    };

    private static string QualityName(YoloTask task) => task switch
    {
        YoloTask.Classify => "Top-1",
        YoloTask.Segment => "mask mAP50-95",
        _ => "mAP50-95"
    };

    /// <param name="epochs">The finished epochs, in order.</param>
    /// <param name="finished">The run is over (ended, stopped or stopped early): also the hints that only make sense at the end.</param>
    public static IReadOnlyList<TrainingHint> Diagnose(IReadOnlyList<TrainingEpoch> epochs, YoloTask task, bool finished)
    {
        var hints = new List<TrainingHint>();
        int n = epochs.Count;
        if (n < MinEpochs)
        {
            return hints;
        }
        string metric = QualityMetric(task);
        double[]? quality = Series(epochs, m => m.TryGetValue(metric, out double v) ? v : null);
        double[]? train = Series(epochs, m => Losses(m, "train/"));
        double[]? validation = Series(epochs, m => Losses(m, "val/"));
        int window = n < 30 ? 3 : 5;
        string name = QualityName(task);

        // ---- not learning: the training error is almost where it started ----
        if (train is not null)
        {
            double[] smooth = Smooth(train, window);
            if (smooth[^1] > train[0] * 0.9)
            {
                hints.Add(new(TrainingFinding.NotLearning,
                    $"The model hardly learns: after {n} epochs the training error fell only from {F(train[0])} to {F(smooth[^1])}. " +
                    "Check the annotations (Review annotations in the Dataset node): wrong or missing boxes teach nothing. " +
                    "A larger Image size helps with small objects, a larger model with hard ones.", true));
                return hints; // overfitting etc. say nothing useful then
            }
        }
        if (quality is null)
        {
            return hints;
        }

        double[] q = Smooth(quality, window);
        int best = Array.IndexOf(quality, quality.Max()); // the first epoch with the highest number (0-based)
        int since = n - 1 - best;
        double peak = q.Max();
        bool dropped = q[^1] < peak - Math.Max(0.005, 0.03 * peak);
        bool plateau = since >= Math.Max(10, n / 5);

        // The validation error is clearly above its lowest point, and the training error still falls.
        bool validationUp = false;
        if (validation is not null)
        {
            double[] v = Smooth(validation, window);
            int lowest = Array.IndexOf(v, v.Min());
            validationUp = lowest <= n - 1 - window && v[^1] > v[lowest] * 1.05;
        }
        bool trainDown = train is null || Smooth(train, window)[^1] < Smooth(train, window)[Math.Min(best, n - 1)];

        if ((dropped || plateau) && trainDown && (validationUp || (validation is null && dropped)))
        {
            string what = dropped
                ? $"{name} fell from {F(quality[best])} (epoch {epochs[best].Epoch}) to {F(q[^1])}"
                : $"{name} has not improved since epoch {epochs[best].Epoch} ({F(quality[best])})";
            hints.Add(new(TrainingFinding.Overfitting,
                $"Looks like overfitting: {what}, while the training error keeps falling - the model learns the training " +
                $"pictures by heart instead of what makes the class. The best weights (epoch {epochs[best].Epoch}) are kept. " +
                "Helps: more and more varied pictures, Aug: copies in the Dataset node, a smaller model; a lower Patience " +
                "stops such runs earlier.", true));
        }
        else if (finished && plateau)
        {
            hints.Add(new(TrainingFinding.Plateau,
                $"No improvement for the last {since} epochs (best: {name} {F(quality[best])} in epoch {epochs[best].Epoch}): " +
                "more epochs will not help. A better model needs better data - more pictures, more varied ones, exact " +
                "annotations - or a larger model or Image size.", false));
        }

        // ---- still improving at the end: more epochs ----
        if (finished && !dropped)
        {
            int span = Math.Max(5, n / 10);
            double before = q[Math.Max(0, n - 1 - span)];
            if (best >= n - 3 && q[^1] - before > Math.Max(0.005, 0.02 * q[^1]))
            {
                hints.Add(new(TrainingFinding.StillImproving,
                    $"Still improving at the end: {name} rose from {F(before)} to {F(q[^1])} over the last {span} epochs. " +
                    "More Epochs will likely give a better model.", true));
            }
        }

        // ---- stopped by Patience ----
        if (finished && epochs[^1].Epochs > epochs[^1].Epoch && hints.All(h => h.Finding != TrainingFinding.Plateau) && since > 0)
        {
            hints.Add(new(TrainingFinding.StoppedEarly,
                $"Stopped at epoch {epochs[^1].Epoch} of {epochs[^1].Epochs}: no improvement since epoch {epochs[best].Epoch}, " +
                "whose weights are kept.", false));
        }
        return hints;
    }

    /// <summary>The sum of the losses with this prefix ("train/box_loss" + "train/cls_loss" + ...); null if none.</summary>
    private static double? Losses(IReadOnlyDictionary<string, double> metrics, string prefix)
    {
        double sum = 0;
        bool any = false;
        foreach ((string key, double value) in metrics)
        {
            if (key.StartsWith(prefix, StringComparison.Ordinal) && key.EndsWith("loss", StringComparison.Ordinal) && double.IsFinite(value))
            {
                sum += value;
                any = true;
            }
        }
        return any ? sum : null;
    }

    /// <summary>One number per epoch; null when an epoch lacks it (then no rule uses it).</summary>
    private static double[]? Series(IReadOnlyList<TrainingEpoch> epochs, Func<IReadOnlyDictionary<string, double>, double?> pick)
    {
        var values = new double[epochs.Count];
        for (int i = 0; i < epochs.Count; i++)
        {
            if (pick(epochs[i].Metrics) is not { } value || !double.IsFinite(value))
            {
                return null;
            }
            values[i] = value;
        }
        return values;
    }

    /// <summary>The trailing mean of the last <paramref name="window"/> values (fewer at the start).</summary>
    private static double[] Smooth(double[] values, int window)
    {
        var result = new double[values.Length];
        double sum = 0;
        for (int i = 0; i < values.Length; i++)
        {
            sum += values[i];
            if (i >= window)
            {
                sum -= values[i - window];
            }
            result[i] = sum / Math.Min(i + 1, window);
        }
        return result;
    }

    private static string F(double value) => value.ToString("0.000", CultureInfo.InvariantCulture);
}
