using System.ComponentModel;
using OpenCvSharp;

namespace VisionNodes.Core.Algorithms;

/// <summary>How a Video / Camera node tells moving objects from the background.</summary>
public enum BackgroundMethod
{
    [Description("Off: no Moving objects / Background outputs (and no extra work).")]
    None,

    [Description("Mixture of Gaussians (MOG2): every pixel's background as a few bell curves - copes with gradual light changes and swaying leaves.")]
    Mog2,

    [Description("K nearest neighbours (KNN): every pixel compared with remembered samples - often cleaner when few pixels move.")]
    Knn
}

/// <summary>What happens to the shadows of moving objects.</summary>
public enum ShadowHandling
{
    [Description("Shadows are recognised (darker, same colour) and left out of the objects.")]
    Ignored,

    [Description("No shadow detection: a shadow counts as part of its object (faster).")]
    PartOfObjects
}

/// <summary>The background model's settings, as the Video / Camera node's parameters give them.</summary>
/// <param name="Threshold">How different a pixel must be to count as moving; 0 = the method's default (16 / 400).</param>
public sealed record BackgroundSettings(BackgroundMethod Method, int History, double Threshold, ShadowHandling Shadows)
{
    public bool IsOn => Method != BackgroundMethod.None;

    /// <summary>OpenCV's defaults: MOG2's varThreshold (a squared Mahalanobis distance) 16, KNN's dist2Threshold 400.</summary>
    public double EffectiveThreshold => Threshold > 0 ? Threshold : Method == BackgroundMethod.Knn ? 400 : 16;

    /// <exception cref="ArgumentOutOfRangeException">History below 1 or a negative threshold.</exception>
    public void Validate()
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(History, 1, nameof(History));
        if (!double.IsFinite(Threshold) || Threshold < 0)
        {
            throw new ArgumentOutOfRangeException(nameof(Threshold), Threshold, "Threshold cannot be negative.");
        }
    }
}

/// <summary>
/// A background model that LEARNS: every frame given to <see cref="Apply"/> updates it, so the frames must come in
/// their order - which is why it lives where frames are read one after the other (the batch's video reader, the
/// camera's thread, the editor's warm-up), not in a node of the graph.
/// </summary>
/// <remarks>
/// <para>
/// MOG2 and KNN are OpenCV's (Zivkovic 2004 / 2006). The learning rate is automatic: 1 / the number of frames seen,
/// down to 1 / History - the model adapts fast at first, then remembers about History frames.
/// </para>
/// <para>
/// The raw result marks shadows 127 (when detected); the mask keeps only 255 - a clean 0 / 255 mask. Mirrored by the
/// exported script (PythonHelpers: _background_model, _background_apply).
/// </para>
/// </remarks>
public sealed class BackgroundModel : IDisposable
{
    private readonly BackgroundSubtractor _subtractor;

    public BackgroundModel(BackgroundSettings settings)
    {
        settings.Validate();
        Settings = settings;
        bool shadows = settings.Shadows == ShadowHandling.Ignored;
        _subtractor = settings.Method switch
        {
            BackgroundMethod.Mog2 => BackgroundSubtractorMOG2.Create(settings.History, settings.EffectiveThreshold, shadows),
            BackgroundMethod.Knn => BackgroundSubtractorKNN.Create(settings.History, settings.EffectiveThreshold, shadows),
            _ => throw new ArgumentException("Background subtraction is off.", nameof(settings))
        };
    }

    public BackgroundSettings Settings { get; }

    /// <summary>Learns from the frame (without keeping its result) - the frames before the ones that are wanted.</summary>
    public void Learn(Mat frame)
    {
        using var raw = new Mat();
        _subtractor.Apply(frame, raw);
    }

    /// <summary>Learns from the frame and returns its moving objects (a 0 / 255 mask; the caller owns it).</summary>
    public Mat Apply(Mat frame)
    {
        using var raw = new Mat();
        _subtractor.Apply(frame, raw);
        var mask = new Mat();
        Cv2.Threshold(raw, mask, 127, 255, ThresholdTypes.Binary); // shadows (127) out, objects (255) in
        return mask;
    }

    /// <summary>What the model currently takes for the background, as a picture (the caller owns it).</summary>
    public Mat Background()
    {
        var background = new Mat();
        _subtractor.GetBackgroundImage(background);
        return background;
    }

    public void Dispose() => _subtractor.Dispose();
}
