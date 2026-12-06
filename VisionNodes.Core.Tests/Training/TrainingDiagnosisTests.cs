using VisionNodes.Core.Training;

namespace VisionNodes.Core.Tests.Training;

/// <summary>
/// The hints about under- and overfitting, on made-up curves shaped like real ones (with some noise: a real
/// validation curve of a small data set is never smooth).
/// </summary>
public sealed class TrainingDiagnosisTests
{
    /// <summary>A detection run: quality (mAP50-95), training and validation loss per epoch (1-based), of <paramref name="total"/> epochs.</summary>
    private static List<TrainingEpoch> Run(int count, Func<int, double> quality, Func<int, double> train, Func<int, double> validation,
        int? total = null) =>
        Enumerable.Range(1, count).Select(e => new TrainingEpoch(e, total ?? count, new Dictionary<string, double>
        {
            ["metrics/mAP50-95(B)"] = quality(e),
            ["metrics/mAP50(B)"] = quality(e) * 1.6,
            // Split like Ultralytics' three losses: the rules use their sum.
            ["train/box_loss"] = train(e) * 0.5, ["train/cls_loss"] = train(e) * 0.3, ["train/dfl_loss"] = train(e) * 0.2,
            ["val/box_loss"] = validation(e) * 0.5, ["val/cls_loss"] = validation(e) * 0.3, ["val/dfl_loss"] = validation(e) * 0.2
        })).ToList();

    /// <summary>+-1 % noise that repeats every 3 epochs.</summary>
    private static double Noise(int epoch) => 1 + 0.01 * (epoch % 3 - 1);

    private static double Falling(int epoch) => 3.0 * Math.Exp(-epoch / 15.0) + 1.0;

    [Fact]
    public void TooFewEpochs_SayNothing() =>
        Assert.Empty(TrainingDiagnosis.Diagnose(Run(TrainingDiagnosis.MinEpochs - 1, e => 0.0, e => 3, e => 3), YoloTask.Detect, finished: true));

    [Fact]
    public void ValidationGettingWorse_WhileTrainingImproves_IsOverfitting_AlreadyDuringTheRun()
    {
        // Best around epoch 15, then the validation loss climbs and the quality falls; the training loss keeps falling.
        List<TrainingEpoch> epochs = Run(40,
            e => (e <= 15 ? 0.5 * e / 15 : 0.5 - 0.005 * (e - 15)) * Noise(e),
            e => Falling(e),
            e => (e <= 15 ? 3.0 - 0.05 * e : 2.25 + 0.04 * (e - 15)) * Noise(e),
            total: 200);

        TrainingHint hint = Assert.Single(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: false));
        Assert.Equal(TrainingFinding.Overfitting, hint.Finding);
        Assert.True(hint.Warning);
        Assert.Contains("epoch 15", hint.Text);

        // At the end of a run stopped by Patience (40 of 200): also why it stopped.
        Assert.Equal([TrainingFinding.Overfitting, TrainingFinding.StoppedEarly],
            TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: true).Select(h => h.Finding));
    }

    [Fact]
    public void StillRisingAtTheEnd_AsksForMoreEpochs_OnlyOnceTheRunIsOver()
    {
        List<TrainingEpoch> epochs = Run(30, e => 0.6 * (1 - Math.Exp(-e / 25.0)), Falling, e => Falling(e) + 0.3);

        Assert.Empty(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: false)); // of course it rises while it runs
        TrainingHint hint = Assert.Single(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: true));
        Assert.Equal(TrainingFinding.StillImproving, hint.Finding);
        Assert.Contains("More Epochs", hint.Text);
    }

    [Fact]
    public void AFlatTrainingLoss_IsNotLearning()
    {
        List<TrainingEpoch> epochs = Run(20, e => 0.01 * Noise(e), e => 3.0 * Noise(e), e => 3.2 * Noise(e));

        TrainingHint hint = Assert.Single(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: false));
        Assert.Equal(TrainingFinding.NotLearning, hint.Finding);
        Assert.Contains("Review annotations", hint.Text);
    }

    [Fact]
    public void NoImprovement_WithoutOverfitting_IsAPlateau_SaidAtTheEnd()
    {
        // Learns quickly, then stays: the validation loss does not climb.
        List<TrainingEpoch> epochs = Run(40, e => Math.Min(0.5, 0.05 * e) * Noise(e), Falling, e => (e <= 10 ? 3.0 - 0.1 * e : 2.0) * Noise(e));

        Assert.Empty(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: false));
        TrainingHint hint = Assert.Single(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: true));
        Assert.Equal(TrainingFinding.Plateau, hint.Finding);
        Assert.False(hint.Warning);
        Assert.Contains("more epochs will not help", hint.Text);
    }

    [Fact]
    public void AGoodRun_SaysNothing()
    {
        // Rises and levels off right at the end: neither still clearly rising nor stuck for long.
        List<TrainingEpoch> epochs = Run(30, e => 0.5 * (1 - Math.Exp(-e / 5.0)), Falling, e => Falling(e) + 0.3);

        Assert.Empty(TrainingDiagnosis.Diagnose(epochs, YoloTask.Detect, finished: true));
    }

    [Fact]
    public void Classification_ReadsTop1_AndItsOneLoss()
    {
        List<TrainingEpoch> epochs = Enumerable.Range(1, 40).Select(e => new TrainingEpoch(e, 40, new Dictionary<string, double>
        {
            ["metrics/accuracy_top1"] = (e <= 12 ? 0.9 * e / 12 : 0.9 - 0.006 * (e - 12)) * Noise(e),
            ["metrics/accuracy_top5"] = 1.0,
            ["train/loss"] = Falling(e),
            ["val/loss"] = (e <= 12 ? 1.0 - 0.03 * e : 0.64 + 0.03 * (e - 12)) * Noise(e)
        })).ToList();

        TrainingHint hint = Assert.Single(TrainingDiagnosis.Diagnose(epochs, YoloTask.Classify, finished: false));
        Assert.Equal(TrainingFinding.Overfitting, hint.Finding);
        Assert.Contains("Top-1", hint.Text);
    }
}
