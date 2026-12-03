using OpenCvSharp;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// The pool of Python workers: reuse, a broken worker replaced, the limit of parallel workers, workers of an old
/// sandbox never reused. Needs VISIONNODES_PYTHON with numpy (skipped otherwise).
/// </summary>
public sealed class PythonWorkerPoolTests
{
    private static readonly Lazy<PythonInterpreter> Interpreter = new(() => PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!));
    private static readonly PythonWorkerOptions Options = new() { Timeout = TimeSpan.FromSeconds(5), MemoryBytes = 512L * 1024 * 1024 };
    private static readonly PythonPort[] NumberOut = [new("result", PythonPortType.Number)];

    private static double Compute(PythonWorker worker, string expression) =>
        (double)worker.Run($"def process():\n    return {expression}\n", [], NumberOut, rgb: true, CancellationToken.None).Outputs[0]!;

    [PythonNodeFact]
    public void AReturnedWorker_ServesTheNextCall()
    {
        using var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 2);
        PythonWorker first;
        using (PythonWorkerPool.Lease lease = pool.Rent(CancellationToken.None))
        {
            first = lease.Worker;
            Assert.Equal(3, Compute(first, "1 + 2"));
        }
        Assert.Equal(1, pool.IdleCount);

        using PythonWorkerPool.Lease again = pool.Rent(CancellationToken.None);

        Assert.Same(first, again.Worker); // no second start of Python
        Assert.Equal(0, pool.IdleCount);
    }

    [PythonNodeFact]
    public void ADiscardedWorker_IsEnded_NotReused()
    {
        using var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 1);
        PythonWorker discarded;
        using (PythonWorkerPool.Lease lease = pool.Rent(CancellationToken.None))
        {
            discarded = lease.Worker;
            Assert.Equal(3, Compute(discarded, "1 + 2"));
            lease.Discard(); // e.g. after a failed import: its Python's state is not to be trusted
        } // disposing the lease after Discard gives nothing back
        Assert.Equal(0, pool.IdleCount);

        using PythonWorkerPool.Lease next = pool.Rent(CancellationToken.None); // the only slot is free again

        Assert.NotSame(discarded, next.Worker);
        Assert.False(discarded.IsAlive);
        Assert.Equal(5, Compute(next.Worker, "2 + 3"));
    }

    [PythonNodeFact]
    public void AStoppedWorker_IsReplaced()
    {
        using var pool = new PythonWorkerPool(Interpreter.Value, Options with { Timeout = TimeSpan.FromSeconds(1) }, maxWorkers: 1);
        PythonWorker stopped;
        using (PythonWorkerPool.Lease lease = pool.Rent(CancellationToken.None))
        {
            stopped = lease.Worker;
            Assert.Throws<TimeoutException>(() => Compute(stopped, "sum(1 for _ in iter(int, 1))")); // never ends: killed
        }
        Assert.Equal(0, pool.IdleCount); // not kept

        using PythonWorkerPool.Lease next = pool.Rent(CancellationToken.None);

        Assert.NotSame(stopped, next.Worker);
        Assert.Equal(4, Compute(next.Worker, "2 * 2"));
    }

    [PythonNodeFact]
    public void NoMoreThanMaxWorkers_RunAtTheSameTime()
    {
        using var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 1);
        PythonWorkerPool.Lease busy = pool.Rent(CancellationToken.None);

        using (var wait = new CancellationTokenSource(TimeSpan.FromMilliseconds(300)))
        {
            Assert.ThrowsAny<OperationCanceledException>(() => pool.Rent(wait.Token)); // waits for the busy one
        }
        busy.Dispose();
        using PythonWorkerPool.Lease free = pool.Rent(CancellationToken.None);

        Assert.Same(busy.Worker, free.Worker);
    }

    [PythonNodeFact]
    public void AfterClear_NoWorkerOfBefore_ServesACall()
    {
        // Clear = the sandbox changed: a worker started with the old isolation must not be reused - neither an idle one
        // nor one that was busy during the change.
        using var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 2);
        PythonWorkerPool.Lease idle = pool.Rent(CancellationToken.None);
        PythonWorkerPool.Lease busy = pool.Rent(CancellationToken.None);
        idle.Dispose();

        pool.Clear();
        busy.Dispose();

        Assert.False(idle.Worker.IsAlive);
        Assert.False(busy.Worker.IsAlive);
        Assert.Equal(0, pool.IdleCount);
        using PythonWorkerPool.Lease fresh = pool.Rent(CancellationToken.None);
        Assert.NotSame(idle.Worker, fresh.Worker);
        Assert.NotSame(busy.Worker, fresh.Worker);
    }

    [PythonNodeFact]
    public void AnIdleWorker_EndsAfterTheIdleTimeout()
    {
        using var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 1, idleTimeout: TimeSpan.FromMilliseconds(300));
        PythonWorker worker;
        using (PythonWorkerPool.Lease lease = pool.Rent(CancellationToken.None))
        {
            worker = lease.Worker;
        }

        DateTime limit = DateTime.UtcNow.AddSeconds(10);
        while (pool.IdleCount > 0 && DateTime.UtcNow < limit)
        {
            Thread.Sleep(50);
        }

        Assert.Equal(0, pool.IdleCount);
        Assert.False(worker.IsAlive);
    }

    [PythonNodeFact]
    public void Dispose_EndsIdleWorkers_AndBusyOnesWhenReturned()
    {
        var pool = new PythonWorkerPool(Interpreter.Value, Options, maxWorkers: 2);
        PythonWorkerPool.Lease idle = pool.Rent(CancellationToken.None);
        PythonWorkerPool.Lease busy = pool.Rent(CancellationToken.None);
        idle.Dispose();

        pool.Dispose();
        Assert.False(idle.Worker.IsAlive);
        Assert.True(busy.Worker.IsAlive); // its call may still be running
        busy.Dispose();

        Assert.False(busy.Worker.IsAlive);
        Assert.Throws<ObjectDisposedException>(() => pool.Rent(CancellationToken.None));
    }
}

/// <summary>The app-wide setup of Python nodes: the notice, the interpreter, what is stored and when nodes may run.</summary>
public sealed class PythonRuntimeTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "python-runtime-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Fact]
    public void NothingRuns_BeforeTheNoticeIsConfirmed_AndAnInterpreterChosen()
    {
        using var runtime = new PythonRuntime(_folder);

        Assert.False(runtime.RisksAcknowledged);
        Assert.Contains("notice about the risks", runtime.NotReadyReason);
        var refused = Assert.Throws<InvalidOperationException>(() => runtime.Rent(CancellationToken.None));
        Assert.Equal(runtime.NotReadyReason, refused.Message);

        runtime.AcknowledgeRisks();

        Assert.True(runtime.RisksAcknowledged);
        Assert.Contains("No Python interpreter is chosen", runtime.NotReadyReason);
    }

    [Fact]
    public void TheIsolation_IsNotReady_WithTheStepThatIsMissing()
    {
        Assert.Equal(PythonIsolationLevel.NotReady, PythonIsolation.Of(null).Level);

        using var runtime = new PythonRuntime(_folder);
        PythonIsolation isolation = PythonIsolation.Of(runtime);

        Assert.Equal(PythonIsolationLevel.NotReady, isolation.Level);
        Assert.Equal("not set up", isolation.Label);
        Assert.Equal(runtime.NotReadyReason, isolation.Description); // the badge's tooltip says what to do
    }

    [PythonNodeFact]
    public void TheIsolation_WithAnInterpreter_IsThisSystemsSandbox()
    {
        using var runtime = new PythonRuntime(_folder);
        runtime.AcknowledgeRisks();
        runtime.UseInterpreter(PythonEnvironment.NodeExecutable!);

        PythonIsolation isolation = PythonIsolation.Of(runtime);
        (PythonSandboxKind kind, string? warning) = runtime.Sandbox!.Value;

        Assert.Contains(PythonIsolation.Describe(kind), isolation.Description);
        if (warning is not null)
        {
            Assert.Contains(warning, isolation.Description); // what is NOT protected is in the tooltip too
        }
        PythonIsolationLevel expected = kind switch
        {
            PythonSandboxKind.LowIntegrity => PythonIsolationLevel.Partial,
            PythonSandboxKind.None => PythonIsolationLevel.None,
            _ => PythonIsolationLevel.Full
        };
        Assert.Equal(expected, isolation.Level);
        if (OperatingSystem.IsMacOS())
        {
            Assert.Equal(PythonIsolationLevel.Full, isolation.Level); // sandbox-exec is part of every macOS
        }
    }

    [Fact]
    public void TheConfirmation_IsStored_ForThisVersionOfTheNotice()
    {
        using (var runtime = new PythonRuntime(_folder))
        {
            runtime.AcknowledgeRisks();
        }
        using (var again = new PythonRuntime(_folder))
        {
            Assert.True(again.RisksAcknowledged);
        }

        // Confirmed an older notice: the current one has to be read and confirmed again.
        File.WriteAllText(Path.Combine(_folder, "python-settings.json"),
            $$"""{"risksAcknowledgedAt":"2026-01-01T00:00:00Z","noticeVersion":{{PythonRuntime.NoticeVersion - 1}}}""");
        using var older = new PythonRuntime(_folder);
        Assert.False(older.RisksAcknowledged);
    }

    [Fact]
    public void DamagedSettings_MeanNothingIsSetUp()
    {
        Directory.CreateDirectory(_folder);
        File.WriteAllText(Path.Combine(_folder, "python-settings.json"), "{ not json");

        using var runtime = new PythonRuntime(_folder);

        Assert.NotNull(runtime.SettingsProblem);
        Assert.False(runtime.RisksAcknowledged);
        Assert.Null(runtime.Settings.InterpreterPath);
    }

    [Fact]
    public void NotAPython_IsRefused_AndChangesNothing()
    {
        using var runtime = new PythonRuntime(_folder);
        runtime.AcknowledgeRisks();

        Assert.Throws<InvalidOperationException>(() => runtime.UseInterpreter(Path.Combine(_folder, "no-python.exe")));

        Assert.Null(runtime.Settings.InterpreterPath);
        Assert.Null(runtime.Interpreter);
    }

    [Fact]
    public void AStoredInterpreterThatIsGone_IsReported_NotThrown()
    {
        Directory.CreateDirectory(_folder);
        string missing = Path.Combine(_folder, "removed-venv", "python.exe");
        File.WriteAllText(Path.Combine(_folder, "python-settings.json"),
            $$"""{"interpreterPath":{{System.Text.Json.JsonSerializer.Serialize(missing)}},"risksAcknowledgedAt":"2026-01-01T00:00:00Z","noticeVersion":{{PythonRuntime.NoticeVersion}}}""");
        using var runtime = new PythonRuntime(_folder);

        runtime.Initialize();

        Assert.Null(runtime.Interpreter);
        Assert.Contains("cannot be used", runtime.InterpreterError);
        Assert.Equal(runtime.InterpreterError, runtime.NotReadyReason);
    }

    [PythonNodeFact]
    public void AChosenInterpreter_IsStored_AndRunsCode()
    {
        using (var runtime = new PythonRuntime(_folder, new PythonWorkerOptions { MemoryBytes = 512L * 1024 * 1024 }))
        {
            runtime.AcknowledgeRisks();
            PythonInterpreter interpreter = runtime.UseInterpreter(PythonEnvironment.NodeExecutable!);

            Assert.NotNull(interpreter.Numpy);
            Assert.Null(runtime.NotReadyReason);
            Assert.NotNull(runtime.Sandbox);
            using PythonWorkerPool.Lease lease = runtime.Rent(CancellationToken.None);
            using var image = new Mat(4, 5, MatType.CV_8UC1, Scalar.All(7));
            PythonCallResult result = lease.Worker.Run("def process(image):\n    return float(image.sum())\n",
                [(new PythonPort("image", PythonPortType.Gray), image)], [new PythonPort("total", PythonPortType.Number)], rgb: true,
                CancellationToken.None);
            Assert.Equal(4 * 5 * 7, (double)result.Outputs[0]!);
        }

        // The next start of the app: the same interpreter, examined again.
        using var next = new PythonRuntime(_folder);
        next.Initialize();
        Assert.Equal(PythonEnvironment.NodeExecutable, next.Settings.InterpreterPath);
        Assert.NotNull(next.Interpreter);
        Assert.Null(next.NotReadyReason);
    }
}
