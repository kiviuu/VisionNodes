using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using OpenCvSharp;

namespace VisionNodes.Core.Scripting;

/// <summary>What <see cref="PythonLimitCheck.Run"/> found.</summary>
/// <param name="Passed">Python started and the call worked within the limits.</param>
/// <param name="Summary">For the user: what happened, how close the limits were, what to change.</param>
/// <param name="MemoryUsed">The most memory the process used, where the system says (see <see cref="PythonWorker.MemoryUsed"/>).</param>
public sealed record PythonLimitCheckResult(bool Passed, string Summary, TimeSpan? StartTime = null, TimeSpan? CallTime = null,
    long? MemoryUsed = null);

/// <summary>
/// Tools > Settings, "Check": one Python process with the limits as the window shows them (before Save), started and
/// given one call of an ordinary size - so a memory limit too low for numpy, or a time limit too short for a usual
/// image, shows up here and not in the middle of a batch run.
/// </summary>
/// <remarks>
/// Its own process, not one of the pool's: the pool's workers have the limits in force, and the check must not take a
/// slot a running evaluation needs. The code is the app's own (fixed), so no approval is involved.
/// </remarks>
public static class PythonLimitCheck
{
    /// <summary>A colour image of 2000 x 2000 pixels (12 MB) - a usual photo; the code works in float, like most numpy code.</summary>
    public const int ImageSide = 2000;

    /// <summary>A 3 x 3 box blur in numpy: a few float copies of the image, the memory profile of ordinary node code.</summary>
    internal const string Code = """
        import numpy as np

        def process(image):
            work = image.astype(np.float32)
            blurred = np.zeros_like(work)
            for dy in range(3):
                for dx in range(3):
                    blurred[1:-1, 1:-1] += work[dy:dy + work.shape[0] - 2, dx:dx + work.shape[1] - 2]
            return np.clip(blurred / 9, 0, 255).astype(np.uint8)
        """;

    private static readonly PythonPort[] Inputs = [new("image", PythonPortType.Image)];
    private static readonly PythonPort[] Outputs = [new("result", PythonPortType.Image)];

    /// <summary>Above this share of a limit, the result warns: heavier code will meet it.</summary>
    private const double Close = 0.75;

    /// <exception cref="OperationCanceledException">Cancelled; the process was stopped.</exception>
    public static PythonLimitCheckResult Run(PythonInterpreter interpreter, PythonWorkerOptions options, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(interpreter);
        ArgumentNullException.ThrowIfNull(options);
        var clock = Stopwatch.StartNew();
        PythonWorker worker;
        try
        {
            worker = PythonWorker.Start(interpreter, options, cancellationToken);
        }
        catch (Exception ex) when (ex is InvalidOperationException or TimeoutException or IOException or Win32Exception)
        {
            return new PythonLimitCheckResult(false,
                $"Python did not start with these limits: {Sentence(ex.Message)} If the memory limit is low, raise it - numpy and " +
                "scikit-image alone need a few hundred MB.");
        }
        using (worker)
        {
            TimeSpan started = clock.Elapsed;
            using var image = new Mat(ImageSide, ImageSide, MatType.CV_8UC3, new Scalar(40, 120, 200));
            clock.Restart();
            try
            {
                PythonCallResult result = worker.Run(Code, [(Inputs[0], image)], Outputs, rgb: true, cancellationToken);
                foreach (object? output in result.Outputs)
                {
                    (output as IDisposable)?.Dispose();
                }
            }
            catch (TimeoutException)
            {
                return new PythonLimitCheckResult(false,
                    $"Python started in {Seconds(started)}, but processing a {ImageSide} x {ImageSide} colour image took longer than " +
                    $"the time limit of {Seconds(options.Timeout)}. Raise the time limit.", started);
            }
            catch (Exception ex) when (ex is PythonCodeException or InvalidOperationException)
            {
                // A MemoryError in Python, or the process ended by its memory limit (Windows' Job, setrlimit, the watch).
                return new PythonLimitCheckResult(false,
                    $"Python started in {Seconds(started)}, but processing a {ImageSide} x {ImageSide} colour image failed: " +
                    $"{Sentence(ex.Message)} If it ran out of memory, raise the memory limit.", started, MemoryUsed: worker.MemoryUsed);
            }
            TimeSpan call = clock.Elapsed;
            long? memory = worker.MemoryUsed;
            return new PythonLimitCheckResult(true, Summary(options, started, call, memory), started, call, memory);
        }
    }

    private static string Summary(PythonWorkerOptions options, TimeSpan started, TimeSpan call, long? memory)
    {
        string text = $"Works: Python started in {Seconds(started)} and processed a {ImageSide} x {ImageSide} colour image in " +
                      $"{Seconds(call)} (limit {Seconds(options.Timeout)})";
        text += memory is { } used ? $", using {Megabytes(used)} of {Megabytes(options.MemoryBytes)}." : ".";
        if (memory is { } peak && peak > options.MemoryBytes * Close)
        {
            text += " That is close to the memory limit: code that keeps more copies of a larger image will be stopped.";
        }
        if (call > options.Timeout * Close)
        {
            text += " That is close to the time limit: heavier code or larger images will be stopped.";
        }
        return text;
    }

    /// <summary>An error message as a sentence: Python's ("MemoryError: Unable to allocate ...") ends without a full stop.</summary>
    private static string Sentence(string message)
    {
        string trimmed = message.Trim();
        return trimmed.EndsWith('.') || trimmed.EndsWith('!') || trimmed.EndsWith('?') ? trimmed : trimmed + ".";
    }

    private static string Seconds(TimeSpan time) => string.Create(CultureInfo.InvariantCulture, $"{time.TotalSeconds:0.0} s");

    private static string Megabytes(long bytes) => string.Create(CultureInfo.InvariantCulture, $"{bytes / (1024 * 1024)} MB");
}
