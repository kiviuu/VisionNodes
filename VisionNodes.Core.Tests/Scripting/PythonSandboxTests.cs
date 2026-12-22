using System.Net;
using System.Net.Sockets;
using OpenCvSharp;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// The SYSTEM sandbox (L6) on its own: these tests switch the Python guard (L5) off, so whatever is refused here is
/// refused by the operating system. Each test also shows that the same action works without the sandbox - otherwise a
/// passing test could just mean the action was impossible anyway.
/// </summary>
public sealed class PythonSandboxTests : IDisposable
{
    private static readonly PythonPort[] ImageIn = [new("image", PythonPortType.Image)];
    private static readonly PythonPort[] NumberOut = [new("value", PythonPortType.Number)];
    private static readonly Lazy<PythonInterpreter> Interpreter = new(() => PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!));
    private readonly Mat _image = new(4, 4, MatType.CV_8UC3, Scalar.All(1));
    private readonly string _userFolder = Path.Combine(Path.GetTempPath(), "visionnodes-sandbox-test", Guid.NewGuid().ToString("N"));

    public PythonSandboxTests() => Directory.CreateDirectory(_userFolder);

    public void Dispose()
    {
        _image.Dispose();
        try
        {
            Directory.Delete(_userFolder, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    private object? Run(PythonWorker worker, string code) =>
        worker.Run(code, [(ImageIn[0], _image)], NumberOut, true, CancellationToken.None).Outputs[0];

    /// <summary>1.0 when the code could write the file, 0.0 when the system refused.</summary>
    private static string TryWrite(string path) => $$"""
        def process(image):
            try:
                with open(r"{{path}}", "w") as f:
                    f.write("written by the worker")
                return 1.0
            except OSError:  # refused (Windows, macOS) or a read-only file system (Linux)
                return 0.0
        """;

    [PythonNodeFact]
    public void Windows_ByDefault_RunsAtLowIntegrity_AndTheSystemRefusesWritesToUserFiles()
    {
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        string target = Path.Combine(_userFolder, "low.txt");

        using (PythonWorker open = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { UseSandbox = false, AuditGuard = false }))
        {
            Assert.Equal(1.0, Run(open, TryWrite(target))); // without any protection the write works
        }
        File.Delete(target);

        using PythonWorker low = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { AuditGuard = false });
        Assert.Equal(PythonSandboxKind.LowIntegrity, low.Sandbox);
        Assert.NotNull(low.SandboxWarning); // reading and network are not covered by Low Integrity: the app says so
        Assert.Equal(0.0, Run(low, TryWrite(target)));
        Assert.False(File.Exists(target));
        Assert.Equal(1.0, Run(low, TryWrite(Path.Combine(low.WorkDirectory, "own.txt")))); // its own folder: allowed
    }

    // ---- AppContainer: on a COPY of the Python installation, so the tests never change permissions of the real one ----

    private static readonly Lazy<PythonInterpreter?> CopiedPython = new(CopyPython);

    /// <summary>
    /// The interpreter's base installation (without tests, Tk, docs) and the venv's numpy, copied once to the temp
    /// folder and reused by later runs. The sandbox's read permission is granted on the copy only.
    /// </summary>
    private static PythonInterpreter? CopyPython()
    {
        if (!OperatingSystem.IsWindows() || PythonEnvironment.NodeExecutable is null)
        {
            return null;
        }
        PythonInterpreter real = Interpreter.Value;
        string root = Path.Combine(Path.GetTempPath(), "visionnodes-appcontainer-python", real.Version);
        string basePrefix = Path.Combine(root, "python"), sitePackages = Path.Combine(root, "site-packages");
        string marker = Path.Combine(root, "complete");
        // The marker alone is not enough: a temp-folder cleanup (Storage Sense) may delete files but leave the marker -
        // then python.exe or numpy's own files are gone and every sandbox test fails with "CreateProcess failed".
        if (!File.Exists(marker) || !File.Exists(Path.Combine(basePrefix, "python.exe"))
            || !File.Exists(Path.Combine(sitePackages, "numpy", "__init__.py")))
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
            string[] skipped = ["site-packages", "test", "tcl", "idlelib", "tkinter", "Doc", "Tools", "include", "libs"];
            CopyFolder(real.BasePrefix, basePrefix, dir => !skipped.Contains(Path.GetFileName(dir), StringComparer.OrdinalIgnoreCase));
            string realSite = real.ExtraSitePackages.Concat([Path.Combine(real.Prefix, "Lib", "site-packages")]).First(Directory.Exists);
            foreach (string package in new[] { "numpy", "numpy.libs" }.Where(p => Directory.Exists(Path.Combine(realSite, p))))
            {
                CopyFolder(Path.Combine(realSite, package), Path.Combine(sitePackages, package), _ => true);
            }
            File.WriteAllText(marker, "");
        }
        var copy = new PythonInterpreter(Path.Combine(basePrefix, "python.exe"), Path.Combine(basePrefix, "python.exe"), [sitePackages],
            real.Version, real.Numpy, null) { Prefix = basePrefix, BasePrefix = basePrefix };
        WindowsAppContainer.Grant(copy);
        return copy;
    }

    private static void CopyFolder(string from, string to, Func<string, bool> includeDirectory)
    {
        Directory.CreateDirectory(to);
        foreach (string file in Directory.GetFiles(from))
        {
            File.Copy(file, Path.Combine(to, Path.GetFileName(file)), overwrite: true);
        }
        foreach (string directory in Directory.GetDirectories(from).Where(includeDirectory))
        {
            CopyFolder(directory, Path.Combine(to, Path.GetFileName(directory)), includeDirectory);
        }
    }

    [PythonNodeFact]
    public void Windows_AppContainer_IsUsedOnceGranted_AndTheSystemBlocksNetworkAndUserFiles()
    {
        if (!OperatingSystem.IsWindows() || CopiedPython.Value is not { } python)
        {
            return;
        }
        Assert.True(WindowsAppContainer.IsGranted(python));
        string secret = Path.Combine(_userFolder, "secret.txt");
        File.WriteAllText(secret, "the user's data");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;

        string read = $$"""
            def process(image):
                try:
                    return float(len(open(r"{{secret}}").read()))
                except PermissionError:
                    return -1.0
            """;
        string connect = $$"""
            import socket
            def process(image):
                try:
                    socket.create_connection(("127.0.0.1", {{port}}), timeout=3).close()
                    return 1.0
                except OSError:
                    return 0.0
            """;

        using (PythonWorker open = PythonWorker.Start(python, new PythonWorkerOptions { UseSandbox = false, AuditGuard = false }))
        {
            Assert.Equal(15.0, Run(open, read));    // without the sandbox: the file can be read...
            Assert.Equal(1.0, Run(open, connect));  // ...and the network used
        }

        using PythonWorker sandboxed = PythonWorker.Start(python, new PythonWorkerOptions { AuditGuard = false });
        Assert.Equal(PythonSandboxKind.AppContainer, sandboxed.Sandbox);
        Assert.Null(sandboxed.SandboxWarning);
        Assert.Equal(-1.0, Run(sandboxed, read));
        Assert.Equal(0.0, Run(sandboxed, connect));
        Assert.Equal(16.0, Run(sandboxed, "import numpy as np\ndef process(image):\n    return float(np.ones((4, 4)).sum())\n"));
    }

    [PythonNodeFact]
    public void Windows_Revoke_RemovesTheGrant()
    {
        if (!OperatingSystem.IsWindows() || CopiedPython.Value is not { } python)
        {
            return;
        }
        WindowsAppContainer.Revoke(python);
        try
        {
            Assert.False(WindowsAppContainer.IsGranted(python));
            using PythonWorker low = PythonWorker.Start(python);
            Assert.Equal(PythonSandboxKind.LowIntegrity, low.Sandbox); // back to the default
        }
        finally
        {
            WindowsAppContainer.Grant(python); // for the other tests
        }
    }

    /// <summary>A new venv of an allowed Python: neither sandbox can run it, so the app says what to do.</summary>
    [PythonNodeFact]
    public void Windows_APartlyGrantedPython_IsRefusedWithAdvice_UntilTheRestIsAllowed()
    {
        if (!OperatingSystem.IsWindows() || CopiedPython.Value is not { } python)
        {
            return;
        }
        PythonInterpreter venv = python with { ExtraSitePackages = [.. python.ExtraSitePackages, _userFolder] };
        Assert.False(WindowsAppContainer.IsPartlyGranted(python));
        Assert.True(WindowsAppContainer.IsPartlyGranted(venv));

        var error = Assert.Throws<InvalidOperationException>(() => PythonWorker.Start(venv));
        Assert.Contains("Allow the AppContainer", error.Message);
        Assert.Equal((PythonSandboxKind.None, error.Message), PythonWorker.SandboxFor(venv));

        WindowsAppContainer.Grant(venv);
        using PythonWorker worker = PythonWorker.Start(venv);
        Assert.Equal(PythonSandboxKind.AppContainer, worker.Sandbox);
    }

    // ---- Linux (bubblewrap) and macOS (sandbox-exec) ----

    [PythonNodeFact]
    public void LinuxAndMac_TheSystemSandbox_HidesUserFiles_AndBlocksTheNetwork()
    {
        if (OperatingSystem.IsWindows())
        {
            return;
        }
        using PythonWorker worker = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { AuditGuard = false });
        if (worker.Sandbox == PythonSandboxKind.None)
        {
            // Without bubblewrap the app must say what is missing. In CI the sandbox is required (it is installed).
            Assert.Null(Environment.GetEnvironmentVariable("VISIONNODES_EXPECT_SANDBOX"));
            Assert.NotNull(worker.SandboxWarning);
            return;
        }
        Assert.Equal(OperatingSystem.IsLinux() ? PythonSandboxKind.Bubblewrap : PythonSandboxKind.MacSandbox, worker.Sandbox);

        string home = Environment.GetEnvironmentVariable("HOME")!;
        string secret = Path.Combine(home, $".visionnodes-sandbox-test-{Guid.NewGuid():N}.txt");
        File.WriteAllText(secret, "the user's data");
        string target = Path.Combine(_userFolder, "outside.txt");
        using var listener = new TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        int port = ((IPEndPoint)listener.LocalEndpoint).Port;
        try
        {
            Assert.Equal(-1.0, Run(worker, $$"""
                def process(image):
                    try:
                        return float(len(open(r"{{secret}}").read()))
                    except OSError:  # not there (Linux: an empty home) or refused (macOS)
                        return -1.0
                """));
            Run(worker, TryWrite(target));
            Assert.False(File.Exists(target)); // Linux: written into the sandbox's own empty /tmp; macOS: refused
            Assert.Equal(0.0, Run(worker, $$"""
                import socket
                def process(image):
                    try:
                        socket.create_connection(("127.0.0.1", {{port}}), timeout=3).close()
                        return 1.0
                    except OSError:
                        return 0.0
                """));
            Assert.Equal(16.0, Run(worker, "import numpy as np\ndef process(image):\n    return float(np.ones((4, 4)).sum())\n"));
        }
        finally
        {
            File.Delete(secret);
        }
    }

    // ---- the worker's folder ----

    [PythonNodeFact]
    public void TheWorkFolder_IsEmptiedAfterEveryCall()
    {
        using PythonWorker worker = PythonWorker.Start(Interpreter.Value);
        Run(worker, "def process(image):\n    open('left.txt', 'w').write('x')\n    return 1.0\n");
        Assert.Empty(Directory.GetFileSystemEntries(worker.WorkDirectory));
        Assert.Equal(0.0, Run(worker, "import os\ndef process(image):\n    return float(os.path.exists('left.txt'))\n"));
    }

    [PythonNodeFact]
    public void FillingTheDisk_StopsTheWorker()
    {
        using PythonWorker worker = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { MaxWorkDirectoryBytes = 20 * 1024 * 1024 });
        var error = Assert.Throws<InvalidOperationException>(() => Run(worker, """
            def process(image):
                with open("big.bin", "wb") as f:
                    while True:
                        f.write(b"x" * 1024 * 1024)
                        f.flush()
            """));
        Assert.Contains("temporary folder", error.Message);
        Assert.False(worker.IsAlive);
    }
}

/// <summary>The list of approved Python code (L1): only code the user approved may run.</summary>
public sealed class PythonCodeTrustTests : IDisposable
{
    private readonly string _file = Path.Combine(Path.GetTempPath(), "visionnodes-trust", Guid.NewGuid().ToString("N"), "trusted.json");

    public void Dispose()
    {
        try
        {
            Directory.Delete(Path.GetDirectoryName(_file)!, recursive: true);
        }
        catch (IOException)
        {
        }
    }

    [Fact]
    public void Trust_IsByContent_AnyChangeNeedsANewApproval()
    {
        var trust = new PythonCodeTrust(_file);
        const string code = "def process(image):\n    return image\n";
        Assert.False(trust.IsTrusted(code));

        trust.Trust(code);
        Assert.True(trust.IsTrusted(code));
        Assert.True(trust.IsTrusted(code.Replace("\n", "\r\n")));         // the same code saved on Windows
        Assert.False(trust.IsTrusted(code.Replace("image\n", "image \n"))); // one character more: not approved

        trust.Revoke(code);
        Assert.False(trust.IsTrusted(code));
    }

    [Fact]
    public void Approvals_AreKept_AcrossStarts()
    {
        new PythonCodeTrust(_file).Trust("def process(image):\n    return image\n");
        Assert.True(new PythonCodeTrust(_file).IsTrusted("def process(image):\n    return image\n"));
    }

    [Fact]
    public void Clear_WithdrawsEveryApproval_AlsoAfterARestart()
    {
        var trust = new PythonCodeTrust(_file);
        trust.Trust("a = 1\n");
        trust.Trust("b = 2\n");

        trust.Clear();

        Assert.Equal(0, trust.Count);
        Assert.False(new PythonCodeTrust(_file).IsTrusted("a = 1\n"));
    }

    [Fact]
    public void ADamagedList_TrustsNothing_AndSaysWhy()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, "{ this is not json");
        var trust = new PythonCodeTrust(_file);
        Assert.Equal(0, trust.Count);
        Assert.NotNull(trust.LoadProblem);
    }

    [Fact]
    public void HandEditedEntries_ThatAreNoHashes_AreIgnored()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(_file)!);
        File.WriteAllText(_file, """{"version":1,"trusted":[{"sha256":"*","trustedAt":"2026-01-01T00:00:00Z"},{"sha256":"","trustedAt":"2026-01-01T00:00:00Z"}]}""");
        Assert.Equal(0, new PythonCodeTrust(_file).Count);
    }
}
