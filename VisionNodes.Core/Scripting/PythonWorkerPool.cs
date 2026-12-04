namespace VisionNodes.Core.Scripting;

/// <summary>
/// Python workers ready for use: starting one costs about a second (Python, numpy, scikit-image), so a worker that
/// finished a call waits for the next one instead of ending. At most <see cref="MaxWorkers"/> run at the same time -
/// parallel evaluations (batch runs) wait for a free one.
/// </summary>
/// <remarks>
/// <para>
/// One worker serves one call at a time: <see cref="Rent"/> hands it out, disposing the <see cref="Lease"/> brings it
/// back. A worker that crashed, timed out or was cancelled is not alive any more and is thrown away on return.
/// </para>
/// <para>
/// <see cref="Clear"/> starts a new "generation": idle workers end now, busy ones when they come back. That is what a
/// change of the sandbox needs (the AppContainer allowed or withdrawn) - a running worker keeps the isolation it was
/// started with, so no worker started before the change may serve a call after it.
/// </para>
/// <para>
/// Workers idle for longer than <see cref="IdleTimeout"/> end: each holds a few hundred MB of memory (numpy, SciPy).
/// </para>
/// <para>Thread-safe.</para>
/// </remarks>
public sealed class PythonWorkerPool : IDisposable
{
    private readonly PythonInterpreter _interpreter;
    private readonly PythonWorkerOptions _options;
    private readonly SemaphoreSlim _slots;
    private readonly List<IdleWorker> _idle = []; // the most recently returned last: reused first, the oldest end first
    private readonly object _gate = new();
    private readonly Timer _sweeper;
    private long _generation;
    private bool _disposed;

    private readonly record struct IdleWorker(PythonWorker Worker, long Generation, DateTime Since);

    /// <param name="maxWorkers">0 = half the processor cores, 1 to 4 (each worker may use its memory limit).</param>
    /// <param name="idleTimeout">null = 2 minutes.</param>
    public PythonWorkerPool(PythonInterpreter interpreter, PythonWorkerOptions? options = null, int maxWorkers = 0,
        TimeSpan? idleTimeout = null)
    {
        _interpreter = interpreter;
        _options = options ?? new PythonWorkerOptions();
        MaxWorkers = maxWorkers > 0 ? maxWorkers : Math.Clamp(Environment.ProcessorCount / 2, 1, 4);
        IdleTimeout = idleTimeout ?? TimeSpan.FromMinutes(2);
        _slots = new SemaphoreSlim(MaxWorkers, MaxWorkers);
        TimeSpan period = TimeSpan.FromTicks(Math.Max(IdleTimeout.Ticks / 2, TimeSpan.FromMilliseconds(100).Ticks));
        _sweeper = new Timer(_ => EndIdle(olderThan: IdleTimeout), null, period, period);
    }

    public PythonInterpreter Interpreter => _interpreter;

    /// <summary>How many workers may run at the same time.</summary>
    public int MaxWorkers { get; }

    /// <summary>A worker unused for this long ends.</summary>
    public TimeSpan IdleTimeout { get; }

    /// <summary>Workers waiting for a call (for tests and the settings window).</summary>
    public int IdleCount
    {
        get
        {
            lock (_gate)
            {
                return _idle.Count;
            }
        }
    }

    /// <summary>
    /// A worker for one call: an idle one, or a new one when none is idle. Waits while <see cref="MaxWorkers"/> are busy.
    /// </summary>
    /// <exception cref="OperationCanceledException">Cancelled while waiting or while the worker started.</exception>
    /// <exception cref="InvalidOperationException">Python could not be started.</exception>
    public Lease Rent(CancellationToken cancellationToken)
    {
        ObjectDisposedException.ThrowIf(_disposed, this);
        _slots.Wait(cancellationToken);
        try
        {
            while (true)
            {
                IdleWorker? candidate = null;
                long generation;
                lock (_gate)
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    generation = _generation;
                    if (_idle.Count > 0)
                    {
                        candidate = _idle[^1];
                        _idle.RemoveAt(_idle.Count - 1);
                    }
                }
                if (candidate is null)
                {
                    return new Lease(this, PythonWorker.Start(_interpreter, _options, cancellationToken), generation);
                }
                if (candidate.Value.Worker.IsAlive && candidate.Value.Generation == generation)
                {
                    return new Lease(this, candidate.Value.Worker, generation);
                }
                candidate.Value.Worker.Dispose(); // died while idle (killed from outside) or from before Clear()
            }
        }
        catch
        {
            _slots.Release();
            throw;
        }
    }

    /// <summary>Idle workers end now, busy ones when they are returned (see remarks).</summary>
    public void Clear()
    {
        lock (_gate)
        {
            _generation++;
        }
        EndIdle(olderThan: TimeSpan.Zero);
    }

    /// <param name="reusable">False: the worker's Python is not to be used again (see <see cref="Lease.Discard"/>).</param>
    private void Return(PythonWorker worker, long generation, bool reusable = true)
    {
        bool keep;
        lock (_gate)
        {
            keep = reusable && !_disposed && worker.IsAlive && generation == _generation;
            if (keep)
            {
                _idle.Add(new IdleWorker(worker, generation, DateTime.UtcNow));
            }
        }
        if (!keep)
        {
            worker.Dispose();
        }
        _slots.Release();
    }

    private void EndIdle(TimeSpan olderThan)
    {
        List<PythonWorker> ending;
        lock (_gate)
        {
            DateTime limit = DateTime.UtcNow - olderThan;
            ending = _idle.Where(w => w.Since <= limit).Select(w => w.Worker).ToList();
            _idle.RemoveAll(w => w.Since <= limit);
        }
        foreach (PythonWorker worker in ending)
        {
            worker.Dispose(); // outside the lock: ending a process takes a moment
        }
    }

    /// <summary>Ends the idle workers; busy ones end when they are returned.</summary>
    public void Dispose()
    {
        lock (_gate)
        {
            if (_disposed)
            {
                return;
            }
            _disposed = true;
        }
        _sweeper.Dispose();
        EndIdle(olderThan: TimeSpan.Zero);
        // _slots is not disposed: a busy worker still returns through it.
    }

    /// <summary>One worker, lent for one call. Dispose returns it (exactly once).</summary>
    public sealed class Lease : IDisposable
    {
        private readonly PythonWorkerPool _pool;
        private readonly long _generation;
        private int _returned;

        internal Lease(PythonWorkerPool pool, PythonWorker worker, long generation)
        {
            _pool = pool;
            Worker = worker;
            _generation = generation;
        }

        public PythonWorker Worker { get; }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _returned, 1) == 0)
            {
                _pool.Return(Worker, _generation);
            }
        }

        /// <summary>
        /// Ends the worker instead of giving it back: its Python is alive, but its state cannot be trusted - e.g. a
        /// failed import left half of a package in sys.modules, and every later import of it fails strangely. The next
        /// rent starts a fresh Python. Disposing the lease afterwards does nothing.
        /// </summary>
        public void Discard()
        {
            if (Interlocked.Exchange(ref _returned, 1) == 0)
            {
                _pool.Return(Worker, _generation, reusable: false);
            }
        }
    }
}
