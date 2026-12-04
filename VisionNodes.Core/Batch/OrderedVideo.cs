using OpenCvSharp;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Batch;

/// <summary>
/// The video of a batch run: the workers finish their frames in any order, the video needs them in the order of the
/// items. Frames that arrive early wait here until the ones before them are written (like <see cref="OrderedCsv"/>).
/// </summary>
/// <remarks>
/// <para>
/// Memory: a waiting frame is a full decoded image. How many can wait is bounded by the run itself - the workers take
/// the items in order, at most N at a time, and the results channel holds a few per worker - so at most a few frames
/// per worker are here at once, however long the video.
/// </para>
/// <para>
/// A FAILED item (its error is in the summary and measurements.csv) has no frame: it is skipped, the video goes on with
/// the next one. Used by the single consumer only - not thread-safe.
/// </para>
/// </remarks>
internal sealed class OrderedVideo(VideoFileWriter writer) : IDisposable
{
    private readonly SortedDictionary<int, Mat?> _waiting = new();
    private int _next;

    /// <summary>The item with index <paramref name="index"/>; <paramref name="frame"/> null = failed (skipped). Takes the frame over.</summary>
    public void Add(int index, Mat? frame)
    {
        _waiting.Add(index, frame);
        while (_waiting.Remove(_next, out Mat? ready))
        {
            WriteAndDispose(ready);
            _next++;
        }
    }

    /// <summary>
    /// The run ended. After a cancellation some items never came: the frames that did are written in order anyway -
    /// the video holds everything that was finished, like measurements.csv.
    /// </summary>
    public void Finish()
    {
        foreach (Mat? frame in _waiting.Values)
        {
            WriteAndDispose(frame);
        }
        _waiting.Clear();
        writer.Dispose();
    }

    private void WriteAndDispose(Mat? frame)
    {
        if (frame is null)
        {
            return;
        }
        try
        {
            writer.Write(frame);
        }
        finally
        {
            frame.Dispose();
        }
    }

    /// <summary>Frames that will never be written (an error ended the run) are freed; the file is closed.</summary>
    public void Dispose()
    {
        foreach (Mat? frame in _waiting.Values)
        {
            frame?.Dispose();
        }
        _waiting.Clear();
        writer.Dispose();
    }
}
