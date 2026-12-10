using System.Collections.Concurrent;
using System.Diagnostics;
using System.Threading.Channels;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.IO;

namespace VisionNodes.Core.Batch;

/// <summary>Settings of one batch run that are not part of the project (they depend on the machine).</summary>
public sealed record BatchOptions
{
    /// <summary>
    /// Half of the logical processors: OpenCV already uses several threads INSIDE many functions, so
    /// running as many images as there are cores would make the threads fight for the same cores
    /// (oversubscription). Worth measuring on a real data set - the best value depends on the graph.
    /// </summary>
    public static int DefaultParallelism => Math.Max(1, Environment.ProcessorCount / 2);

    /// <summary>How many images are processed at the same time. Memory grows with it: every image in
    /// progress keeps all its intermediate results (10 steps x 36 MB for a 12 Mpx photo).</summary>
    public int MaxParallelism { get; init; } = DefaultParallelism;

    public int JpegQuality { get; init; } = 95;
}

/// <summary>Progress after each finished image.</summary>
public readonly record struct BatchProgress(int Completed, int Total, int Failed, string LastFile);

public sealed record BatchFailure(string SourcePath, string Message)
{
    /// <summary>"a.png" or "clip.mp4 #120" (see BatchItem.Label).</summary>
    public string Label { get; init; } = Path.GetFileName(SourcePath);
}

/// <summary>What happened in a run.</summary>
/// <param name="Cancelled">True when the caller cancelled; <paramref name="Completed"/> images were finished.</param>
public sealed record BatchSummary(int Total, int Completed, bool Cancelled, TimeSpan Elapsed,
    IReadOnlyList<BatchFailure> Failures)
{
    public int Failed => Failures.Count;

    public int Succeeded => Completed - Failed;
}

/// <summary>
/// Runs a <see cref="BatchPlan"/>: every image goes through the graph, the result is saved, the numbers
/// go to measurements.csv. Several images are processed in parallel.
/// </summary>
/// <remarks>
/// <para>Structure (producers -> channel -> one consumer):</para>
/// <code>
///                 +-- worker 1: evaluate graph -> save image --+
///  plan.Items ----+-- worker 2: evaluate graph -> save image --+--> Channel --> consumer: CSV row, progress
///                 +-- worker N ...                           --+
/// </code>
/// <para>
/// WORKERS: Parallel.ForEachAsync - the standard tool for "process this list with at most N at a time".
/// Each image is CPU work from start to end (decode, filters, encode), so the workers do all of it.
/// </para>
/// <para>
/// CONSUMER: some things must happen one at a time - writing lines into ONE file, counting progress.
/// Instead of a lock around them, workers send their results into a Channel and a single consumer task
/// processes them: "many producers, one consumer". The channel is BOUNDED: if the consumer ever falls
/// behind, workers wait (back-pressure) instead of piling up results in memory.
/// </para>
/// <para>
/// CACHES: every image needs an EvaluationCache (it is not thread-safe, so one per image in progress).
/// They are pooled (ConcurrentBag) and reused: at most N exist, and a cache that saw the previous image
/// still holds results of branches that do not depend on the file (e.g. a second "Load image" with a
/// background), which are then not computed again.
/// </para>
/// </remarks>
public static class BatchRunner
{
    /// <returns>The summary; a cancellation by the caller is a normal result (Cancelled = true), not an exception.</returns>
    /// <exception cref="IOException">The output folder or measurements.csv cannot be written (e.g. the CSV is open in Excel).</exception>
    public static async Task<BatchSummary> RunAsync(BatchPlan plan, BatchOptions? options = null,
        IProgress<BatchProgress>? progress = null, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        options ??= new BatchOptions();
        ArgumentOutOfRangeException.ThrowIfLessThan(options.MaxParallelism, 1);
        var stopwatch = Stopwatch.StartNew();

        // Fail fast, before any work: a locked CSV or a read-only folder is found now, not after an hour.
        Directory.CreateDirectory(plan.OutputFolder);
        await using CsvFiles csv = await CsvFiles.OpenAsync(plan).ConfigureAwait(false);
        DatasetWriter? dataset = plan.Dataset is null ? null : DatasetWriter.Open(plan.Dataset);
        // A video result: its file is checked now too (a player holding it open), the encoder starts with the first frame.
        using OrderedVideo? video = plan.Video is { } v
            ? new OrderedVideo(new VideoFileWriter(v.FilePath, v.Format, v.FramesPerSecond))
            : null;

        // Cancelled by the caller OR by us, when the consumer fails (e.g. the disk is full): the workers
        // must stop then too, otherwise they would wait forever on a full channel nobody reads.
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);

        Channel<BatchItemResult> results = Channel.CreateBounded<BatchItemResult>(
            new BoundedChannelOptions(options.MaxParallelism * 4) { SingleReader = true });

        // Task.Run: the consumer loop runs on the thread pool, never on the caller's (UI) thread.
        Task<(int Completed, List<BatchFailure> Failures)> consumer =
            Task.Run(() => ConsumeAsync(results.Reader, csv, dataset, video, plan.Items.Count, progress, stop));

        var caches = new ConcurrentBag<EvaluationCache>();
        bool cancelled = false;
        try
        {
            var parallel = new ParallelOptions { MaxDegreeOfParallelism = options.MaxParallelism, CancellationToken = stop.Token };
            if (plan.IsVideo)
            {
                await RunVideoAsync(plan, options, parallel, caches, results.Writer, stop.Token).ConfigureAwait(false);
            }
            else
            {
                await Parallel.ForEachAsync(plan.Items, parallel, async (item, token) =>
                {
                    BatchItemResult result = Process(plan, item, null, caches, options, token);
                    await results.Writer.WriteAsync(result, token).ConfigureAwait(false);
                }).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (stop.IsCancellationRequested)
        {
            // Our cancellation. If the CALLER asked for it, it is a normal outcome. Otherwise the consumer
            // failed and cancelled the workers - its exception comes out of "await consumer" below.
            cancelled = cancellationToken.IsCancellationRequested;
        }
        finally
        {
            // No worker is running any more (ForEachAsync returns only after all bodies finished).
            results.Writer.Complete(); // lets the consumer's loop end after the last result
            foreach (EvaluationCache cache in caches)
            {
                cache.Dispose();
            }
        }

        (int completed, List<BatchFailure> failures) = (0, []);
        try
        {
            (completed, failures) = await consumer.ConfigureAwait(false);
        }
        finally
        {
            // Results the consumer never read (it failed): their video frames are native memory - free them now.
            while (results.Reader.TryRead(out BatchItemResult? left))
            {
                left.VideoFrame?.Dispose();
            }
        }
        // Also after a cancellation: the data set's shared files then describe the items that were finished, the video
        // holds the frames that were finished.
        dataset?.Finish();
        video?.Finish();
        return new BatchSummary(plan.Items.Count, completed, cancelled, stopwatch.Elapsed, failures);
    }

    /// <summary>One image: runs on a worker (thread-pool) thread. Errors become a failed result.</summary>
    /// <summary>
    /// A video: producer - consumers. ONE reader decodes the video in order (Grab for the frames in between,
    /// Retrieve only for the wanted ones) and puts the frames into a small bounded channel; the workers take them
    /// out and evaluate the graph in parallel, as for files.
    /// </summary>
    /// <remarks>
    /// <para>
    /// Why not let every worker seek to its frame: in a compressed video a frame can only be decoded from the
    /// previous key frame on - N workers seeking would decode the same stretches N times, and seeking is not
    /// exact for every format. Reading in order is exact and decodes every frame once.
    /// </para>
    /// <para>
    /// The channel is BOUNDED (two frames per worker): a fast reader waits when the workers are busy, so a long
    /// 4K video never fills the memory with decoded frames. Every frame that was read is disposed exactly once:
    /// by the worker after processing, or below if the run stops first.
    /// </para>
    /// </remarks>
    private static async Task RunVideoAsync(BatchPlan plan, BatchOptions options, ParallelOptions parallel,
        ConcurrentBag<EvaluationCache> caches, ChannelWriter<BatchItemResult> results, CancellationToken token)
    {
        Channel<(BatchItem Item, VideoFrame? Frame)> frames = Channel.CreateBounded<(BatchItem, VideoFrame?)>(
            new BoundedChannelOptions(options.MaxParallelism * 2) { SingleWriter = true });
        // The reader's own stop: cancelled in any case when the workers are done - also when they stopped with an
        // error (then nobody would ever make room in the channel again, and the reader would wait forever).
        using var readerStop = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task reader = Task.Run(() => ReadFramesAsync(plan, frames.Writer, readerStop.Token), readerStop.Token);
        try
        {
            await Parallel.ForEachAsync(frames.Reader.ReadAllAsync(token), parallel, async (work, workerToken) =>
            {
                BatchItemResult result;
                try
                {
                    result = work.Frame is null
                        ? new BatchItemResult(work.Item, $"The video ended before frame {work.Item.Frame}.",
                            new double?[plan.Columns.Count], new MeasurementTable?[plan.Tables.Count])
                        : Process(plan, work.Item, work.Frame, caches, options, workerToken);
                }
                finally
                {
                    work.Frame?.Dispose();
                }
                await results.WriteAsync(result, workerToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            // First make sure the reader has stopped - only then can no frame arrive after the cleanup below.
            await readerStop.CancelAsync().ConfigureAwait(false);
            try
            {
                await reader.ConfigureAwait(false);
            }
            catch
            {
                // Its error (if any) was already passed to the workers through the channel; here it only has to end.
            }
            // Stopped early: frames read but never processed are still ours to free.
            while (frames.Reader.TryRead(out (BatchItem Item, VideoFrame? Frame) left))
            {
                left.Frame?.Dispose();
            }
        }
    }

    /// <summary>The producer: every planned frame in order, or null for those past the video's real end.</summary>
    /// <remarks>
    /// With background subtraction on (the Video node's Background) the reader also runs the background model: it
    /// starts Warm-up frames before the first wanted one and learns from EVERY frame - also those Step skips - so the
    /// model sees the scene's real time line. Each wanted frame gets its mask and background along. The model is the
    /// one stateful part of a batch run, and this single reader is the one place that sees all frames in order.
    /// </remarks>
    private static async Task ReadFramesAsync(BatchPlan plan, ChannelWriter<(BatchItem, VideoFrame?)> writer,
        CancellationToken token)
    {
        Exception? failure = null;
        try
        {
            var source = (VideoNode)plan.Snapshot.Nodes.First(n => n.Id == plan.SourceNodeId);
            BackgroundSettings settings = source.BackgroundSettings;
            using BackgroundModel? model = settings.IsOn ? new BackgroundModel(settings) : null;
            using VideoCapture capture = VideoFile.Open(plan.Items[0].SourcePath);
            double fps = capture.Fps;
            int position = plan.Items[0].Frame!.Value;
            if (model is not null)
            {
                position = Math.Max(0, position - Math.Max(0, source.WarmUp));
            }
            capture.Set(VideoCaptureProperties.PosFrames, position); // jump to the first frame needed, once
            using var skipped = new Mat();
            bool ended = false;
            foreach (BatchItem item in plan.Items)
            {
                token.ThrowIfCancellationRequested();
                int wanted = item.Frame!.Value;
                while (!ended && position < wanted)
                {
                    // Without a model: decode without converting - the cheap way to skip a frame. With one: the model
                    // must see the picture.
                    ended = model is null ? !capture.Grab() : !(capture.Read(skipped) && !skipped.Empty());
                    if (!ended)
                    {
                        model?.Learn(skipped);
                    }
                    position++;
                }
                VideoFrame? frame = null;
                if (!ended)
                {
                    var image = new Mat();
                    if (capture.Read(image) && !image.Empty())
                    {
                        frame = model is null
                            ? new VideoFrame(image, wanted, VideoFile.TimeOf(wanted, fps))
                            : new VideoFrame(image, wanted, VideoFile.TimeOf(wanted, fps))
                            {
                                Moving = model.Apply(image), Background = model.Background()
                            };
                    }
                    else
                    {
                        image.Dispose();
                        ended = true; // the container's frame count was an estimate
                    }
                    position++;
                }
                try
                {
                    await writer.WriteAsync((item, frame), token).ConfigureAwait(false);
                }
                catch
                {
                    frame?.Dispose(); // never handed over: ours to free
                    throw;
                }
            }
        }
        catch (Exception ex)
        {
            failure = ex;
            throw;
        }
        finally
        {
            // Complete (with the error, if any): the workers' ReadAllAsync ends instead of waiting forever.
            writer.TryComplete(failure is OperationCanceledException ? null : failure);
        }
    }

    private static BatchItemResult Process(BatchPlan plan, BatchItem item, VideoFrame? frame,
        ConcurrentBag<EvaluationCache> caches, BatchOptions options, CancellationToken token)
    {
        EvaluationCache cache = caches.TryTake(out EvaluationCache? pooled) ? pooled : new EvaluationCache();
        var measurements = new double?[plan.Columns.Count];
        var tables = new MeasurementTable?[plan.Tables.Count];
        try
        {
            // This image's own copy of the source node; all other nodes are shared (read-only).
            GraphSnapshot snapshot = frame is not null
                ? plan.Snapshot.WithChangedNode<VideoNode>(plan.SourceNodeId, source => source.BatchFrame = frame)
                : plan.Snapshot.WithChangedNode<ImageFolderNode>(plan.SourceNodeId, source => source.BatchFile = item.SourcePath);
            snapshot = GroundTruthNode.Bind(snapshot, SourceItem.Of(item)); // the ground truth of THIS image
            GraphEvaluator.Evaluate(snapshot, cache, token);

            for (int i = 0; i < measurements.Length; i++)
            {
                OutputRef column = plan.Columns[i].Output;
                measurements[i] = cache.GetNumber(column.NodeId, column.PortId);
            }
            for (int i = 0; i < tables.Length; i++)
            {
                // Immutable, so it can leave the cache as it is (the cache may replace it for the next image).
                OutputRef output = plan.Tables[i].Output;
                tables[i] = cache.GetTable(output.NodeId, output.PortId);
            }

            Mat? resultImage = null; // borrowed from the cache: only read (encoded / converted), never disposed here
            if (plan.Result is { } result)
            {
                resultImage = cache.GetImage(result.NodeId, result.PortId);
                if (resultImage is null)
                {
                    return new BatchItemResult(item, FirstFailure(snapshot, cache) ?? "The Output node received no image.",
                        measurements, tables);
                }
                if (plan.Video is null)
                {
                    ImageFile.Save(resultImage, item.OutputPath, options.JpegQuality);
                }
            }

            IReadOnlyList<DatasetEntry>? entries = null;
            if (plan.Dataset is { } dataset)
            {
                // The node itself checked its inputs (size); if it failed, its message is the item's error.
                if (cache.GetOutcome(dataset.NodeId)?.Status != NodeStatus.Succeeded)
                {
                    return new BatchItemResult(item, FirstFailure(snapshot, cache) ?? "The Dataset node received no objects.",
                        measurements, tables);
                }
                // Per class: its label map, or null for a class input that is not connected.
                var labels = dataset.Objects.Select(o => o is { } source ? cache.GetImage(source.NodeId, source.PortId) : null).ToList();
                entries = DatasetWriter.WriteItem(dataset, item, cache.GetImage(dataset.Image.NodeId, dataset.Image.PortId)!,
                    labels, options.JpegQuality);
            }
            // A video result: converted HERE, in parallel - the single consumer then only encodes. A copy, as the cache
            // may replace its image with the next item's. Made last, so no early return above can leak it.
            Mat? videoFrame = plan.Video is not null && resultImage is not null ? VideoFileWriter.ToBgr8(resultImage) : null;
            return new BatchItemResult(item, null, measurements, tables) { Dataset = entries, VideoFrame = videoFrame };
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // One bad file (or a full disk for one image) must not stop the other 999.
            return new BatchItemResult(item, ex.Message, measurements, tables);
        }
        finally
        {
            // Back to the pool also after a cancellation: the evaluator keeps a cache consistent.
            caches.Add(cache);
        }
    }

    /// <summary>"Image folder: 'x.png' is not a supported image." - the node that failed first.</summary>
    private static string? FirstFailure(GraphSnapshot snapshot, EvaluationCache cache) =>
        snapshot.Nodes
            .Where(node => cache.GetOutcome(node.Id)?.Status == NodeStatus.Failed)
            .Select(node => $"{BatchPlan.DisplayNameOf(node)}: {cache.GetOutcome(node.Id)!.Message}")
            .FirstOrDefault();

    /// <summary>The single consumer: CSV rows, the data set's shared part, the video and progress, one result at a time.</summary>
    private static async Task<(int, List<BatchFailure>)> ConsumeAsync(ChannelReader<BatchItemResult> reader,
        CsvFiles csv, DatasetWriter? dataset, OrderedVideo? video, int total, IProgress<BatchProgress>? progress,
        CancellationTokenSource stop)
    {
        int completed = 0;
        var failures = new List<BatchFailure>();
        try
        {
            // No token here on purpose: after a cancellation the results of images that DID finish are
            // still recorded. The loop ends when the writer side is completed and the channel is empty.
            await foreach (BatchItemResult result in reader.ReadAllAsync().ConfigureAwait(false))
            {
                completed++;
                // First: from here on the video owns the frame (it disposes it), whatever fails below.
                video?.Add(result.Item.Index, result.VideoFrame);
                if (result.Error is not null)
                {
                    failures.Add(new BatchFailure(result.Item.SourcePath, result.Error) { Label = result.Item.Label });
                }
                await csv.AddAsync(result).ConfigureAwait(false);
                if (result.Dataset is not null)
                {
                    dataset!.Add(result.Dataset);
                }
                progress?.Report(new BatchProgress(completed, total, failures.Count, result.Item.Label));
            }
            return (completed, failures);
        }
        catch
        {
            await stop.CancelAsync().ConfigureAwait(false); // stop the workers, see RunAsync
            throw;
        }
    }

    /// <summary>
    /// The CSV files of one run: measurements.csv (one row per image) and one objects file per Table output
    /// (one row per object). All are opened BEFORE the run starts, so a locked file is reported at once.
    /// Used by the single consumer only.
    /// </summary>
    private sealed class CsvFiles : IAsyncDisposable
    {
        private readonly List<OrderedCsv> _tables = new();
        private OrderedCsv? _measurements;

        public static async Task<CsvFiles> OpenAsync(BatchPlan plan)
        {
            var files = new CsvFiles();
            try
            {
                if (plan.CsvPath is not null)
                {
                    files._measurements = OrderedCsv.Create(plan.CsvPath,
                        ["file", "status", "error", .. plan.Columns.Select(c => OrderedCsv.Text(c.Header))]);
                }
                foreach (TableExport table in plan.Tables)
                {
                    files._tables.Add(OrderedCsv.Create(table.FilePath, ["file", .. table.Columns.Select(OrderedCsv.Text)]));
                }
                return files;
            }
            catch
            {
                await files.DisposeAsync().ConfigureAwait(false); // close the files opened so far
                throw;
            }
        }

        public async Task AddAsync(BatchItemResult result)
        {
            string file = OrderedCsv.Text(result.Item.Label); // a file called "=cmd|...png" stays text in Excel
            int index = result.Item.Index;

            if (_measurements is not null)
            {
                await _measurements.AddAsync(index,
                [
                    [file, result.Error is null ? "ok" : "failed", OrderedCsv.Text(result.Error ?? ""), .. result.Measurements.Select(OrderedCsv.Number)]
                ]).ConfigureAwait(false);
            }

            for (int i = 0; i < _tables.Count; i++)
            {
                // A failed image adds no rows; its error is in measurements.csv.
                IReadOnlyList<IReadOnlyList<string>> rows = result.Tables[i] is { } table
                    ? table.Rows.Select(row => (IReadOnlyList<string>)[file, .. row.Select(v => OrderedCsv.Number(v))]).ToList()
                    : [];
                await _tables[i].AddAsync(index, rows).ConfigureAwait(false);
            }
        }

        public async ValueTask DisposeAsync()
        {
            if (_measurements is not null)
            {
                await _measurements.DisposeAsync().ConfigureAwait(false);
            }
            foreach (OrderedCsv table in _tables)
            {
                await table.DisposeAsync().ConfigureAwait(false);
            }
        }
    }
}
