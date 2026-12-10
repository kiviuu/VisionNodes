using System.Collections.Concurrent;
using OpenCvSharp;
using OpenCvSharp.Dnn;

namespace VisionNodes.Core.IO;

/// <summary>
/// Loaded ONNX models, shared by the whole app: loading one takes from tens of milliseconds to seconds, so it is
/// done once per file - not on every evaluation.
/// </summary>
/// <remarks>
/// An OpenCV <see cref="Net"/> must not run on two threads at once (Forward writes into the net's own buffers),
/// but a batch run evaluates several images in parallel. So each file has a small pool: a thread rents a net,
/// runs it, gives it back; a second thread at the same time gets a second net. A changed file (newer write time
/// or other size, e.g. after training again) is loaded anew.
/// </remarks>
public static class OnnxNetworks
{
    /// <summary>The default of <see cref="MaxFiles"/>.</summary>
    public const int DefaultMaxFiles = 4;

    private static int _maxFiles = DefaultMaxFiles;

    private static readonly object Gate = new();
    private static readonly Dictionary<string, Model> Models = new(StringComparer.Ordinal);

    /// <summary>
    /// Files kept loaded; the one used longest ago is dropped beyond this (Tools > Settings). Lowering it drops the
    /// surplus at once - a net still in use ends when it is given back.
    /// </summary>
    public static int MaxFiles
    {
        get
        {
            lock (Gate)
            {
                return _maxFiles;
            }
        }
        set
        {
            ArgumentOutOfRangeException.ThrowIfLessThan(value, 1);
            lock (Gate)
            {
                _maxFiles = value;
                DropOldest();
            }
        }
    }

    /// <summary>A net to use on this thread only; disposing gives it back to the pool.</summary>
    public sealed class Lease : IDisposable
    {
        private readonly Model _model;
        private bool _returned;

        internal Lease(Model model, Net net)
        {
            _model = model;
            Net = net;
        }

        public Net Net { get; }

        public OnnxModelInfo Info => _model.Info;

        public void Dispose()
        {
            if (!_returned)
            {
                _returned = true;
                _model.Return(Net);
            }
        }
    }

    internal sealed class Model(string path, DateTime written, long length, OnnxModelInfo info)
    {
        private readonly ConcurrentBag<Net> _free = new();
        private volatile bool _retired;

        public string Path { get; } = path;
        public DateTime Written { get; } = written;
        public long Length { get; } = length;
        public OnnxModelInfo Info { get; } = info;
        public long LastUse { get; set; }

        public Net Rent() => _free.TryTake(out Net? net) ? net : Load(Path);

        public void Return(Net net)
        {
            if (_retired)
            {
                net.Dispose();
                return;
            }
            _free.Add(net);
            if (_retired && _free.TryTake(out Net? late)) // retired while we were adding: do not keep it
            {
                late.Dispose();
            }
        }

        /// <summary>No more rents; free nets are disposed now, rented ones when they come back.</summary>
        public void Retire()
        {
            _retired = true;
            while (_free.TryTake(out Net? net))
            {
                net.Dispose();
            }
        }
    }

    /// <summary>A net of the model in <paramref name="path"/> and what the file says about it.</summary>
    /// <exception cref="FileNotFoundException">No such file.</exception>
    /// <exception cref="InvalidOperationException">OpenCV cannot load the model (the message says why).</exception>
    public static Lease Rent(string path)
    {
        string full = System.IO.Path.GetFullPath(path);
        var file = new FileInfo(full);
        if (!file.Exists)
        {
            throw new FileNotFoundException($"The model file was not found: {full}", full);
        }

        Model model;
        lock (Gate)
        {
            if (!Models.TryGetValue(full, out Model? cached) || cached.Written != file.LastWriteTimeUtc || cached.Length != file.Length)
            {
                cached?.Retire();
                OnnxModelInfo info = OnnxModelInfo.Read(full);
                cached = new Model(full, file.LastWriteTimeUtc, file.Length, info);
                Models[full] = cached;
                DropOldest();
            }
            model = cached;
            model.LastUse = Environment.TickCount64;
        }
        // Loading a second net (two threads at once) happens outside the lock: it may take seconds.
        return new Lease(model, model.Rent());
    }

    private static void DropOldest()
    {
        while (Models.Count > _maxFiles) // under Gate
        {
            Model oldest = Models.Values.MinBy(m => m.LastUse)!;
            oldest.Retire();
            Models.Remove(oldest.Path);
        }
    }

    /// <summary>
    /// Reads the file as bytes and hands them to OpenCV: its own file reading cannot open paths with non-ASCII
    /// characters on Windows (a user folder named "Łukasz").
    /// </summary>
    private static Net Load(string path)
    {
        byte[] bytes = FileRetry.Run(() => File.ReadAllBytes(path));
        try
        {
            Net net = CvDnn.ReadNetFromOnnx(bytes) ?? throw new InvalidOperationException("OpenCV returned no network.");
            if (net.Empty())
            {
                net.Dispose();
                throw new InvalidOperationException("OpenCV returned an empty network.");
            }
            return net;
        }
        catch (OpenCVException ex)
        {
            throw new InvalidOperationException(
                $"OpenCV could not load the model: {ex.ErrMsg}. Export it again as ONNX with opset 12 to 17 and without end-to-end NMS if it uses newer operations.", ex);
        }
    }
}
