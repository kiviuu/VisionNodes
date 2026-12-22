using OpenCvSharp;
using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// The worker process of the Python node: it computes, and it refuses what a node must not do. Every isolation layer is
/// tested with a real attempt - network, new processes, writing into the user's files, native libraries, endless loops,
/// memory, crashes. Runs where VISIONNODES_PYTHON points to a Python with numpy (skipped otherwise).
/// </summary>
public sealed class PythonWorkerTests : IDisposable
{
    private static readonly PythonPort[] ImageIn = [new("image", PythonPortType.Image)];
    private static readonly PythonPort[] ImageOut = [new("result", PythonPortType.Image)];
    private static readonly Lazy<PythonInterpreter> Interpreter = new(() => PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!));
    private readonly PythonWorker _worker;
    private readonly Mat _image = new(20, 30, MatType.CV_8UC3, new Scalar(10, 20, 30)); // B=10, G=20, R=30

    public PythonWorkerTests()
    {
        _worker = PythonEnvironment.NodeExecutable is null
            ? null!
            : PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { Timeout = TimeSpan.FromSeconds(5), MemoryBytes = 512L * 1024 * 1024 });
    }

    public void Dispose()
    {
        _worker?.Dispose();
        _image.Dispose();
    }

    private PythonCallResult Run(string code, PythonPort[]? outputs = null, bool rgb = true, TimeSpan? timeout = null) =>
        _worker.Run(code, [(ImageIn[0], _image)], outputs ?? ImageOut, rgb, CancellationToken.None, timeout);

    /// <summary>The code ran, but the guard stopped it: an ordinary node error that names what was refused.</summary>
    private void AssertBlocked(string code, string expected)
    {
        var error = Assert.Throws<PythonCodeException>(() => Run(code));
        Assert.Contains("not allowed in a Python node", error.Message);
        Assert.Contains(expected, error.Message);
        Assert.True(_worker.IsAlive); // a refused action is not a reason to restart
    }

    [PythonNodeFact]
    public void Computes_InRgb_AndReturnsBgr()
    {
        // In RGB order the first channel is red (30); the code adds 1 to it only.
        using DisposableResult result = Disposing(Run("""
            def process(image):
                out = image.copy()
                out[:, :, 0] += 1
                return out
            """));
        var mat = (Mat)result.Outputs[0]!;
        Assert.Equal(new Vec3b(10, 20, 31), mat.At<Vec3b>(5, 5)); // back in BGR: red is the third value
    }

    [PythonNodeFact]
    public void Converts_ScikitImageStyleResults_ToTheDeclaredOutputs()
    {
        PythonPort[] outputs = [new("gray", PythonPortType.Gray), new("mask", PythonPortType.Mask),
            new("labels", PythonPortType.Labels), new("count", PythonPortType.Number)];
        using DisposableResult result = Disposing(Run("""
            import numpy as np
            def process(image):
                gray = image.mean(axis=2) / 255.0                # float 0..1, as scikit-image returns
                mask = gray > 0.05                               # bool
                labels = np.where(mask, 7, 0)                    # integers
                return gray, mask, labels, int(mask.sum())
            """, outputs));
        Assert.Equal(20, ((Mat)result.Outputs[0]!).At<byte>(0, 0));     // mean 20 of 255 -> back to 20
        Assert.Equal(255, ((Mat)result.Outputs[1]!).At<byte>(0, 0));
        Assert.Equal(7, ((Mat)result.Outputs[2]!).At<int>(0, 0));
        Assert.Equal(600.0, result.Outputs[3]);
    }

    [PythonNodeFact]
    public void Prints_DoNotBreakTheProtocol_AndAreReturned()
    {
        using DisposableResult result = Disposing(Run("""
            import os
            def process(image):
                print("hello from the node")
                os.write(1, b"raw bytes on descriptor 1")  # C-level stdout: must not reach the protocol
                return image
            """));
        Assert.Contains("hello from the node", result.Printed);
        Assert.NotNull(result.Outputs[0]);
    }

    [PythonNodeFact]
    public void WhatWasPrintedBeforeAnError_ComesWithTheError()
    {
        var error = Assert.Throws<PythonCodeException>(() => Run("""
            def process(image):
                print("shape", image.shape)
                raise ValueError("bad")
            """));
        Assert.Contains("shape (20, 30, 3)", error.Printed);
    }

    [PythonNodeFact]
    public void PrintsDoNotCarryOver_ToTheNextCall()
    {
        Assert.Throws<PythonCodeException>(() => Run("def process(image):\n    print('first')\n    raise ValueError()\n"));

        using DisposableResult result = Disposing(Run("def process(image):\n    print('second')\n    return image\n"));
        Assert.DoesNotContain("first", result.Printed);
    }

    [PythonNodeFact]
    public void AnException_IsANodeError_WithTheUsersLine()
    {
        var error = Assert.Throws<PythonCodeException>(() => Run("""
            def process(image):
                x = 1
                return image / 0 + undefined_name
            """));
        Assert.Contains("NameError", error.Message);
        Assert.Contains("line 3", error.PythonTraceback);
        Assert.True(_worker.IsAlive);
        Assert.NotNull(Run("def process(image):\n    return image").Outputs[0]); // the same worker goes on
    }

    [PythonNodeFact]
    public void Network_IsBlocked() =>
        AssertBlocked("""
            import socket
            def process(image):
                socket.create_connection(("example.com", 80), timeout=2)
            """, "network access");

    [PythonNodeFact]
    public void NewProcesses_AreBlocked()
    {
        AssertBlocked("""
            import subprocess, sys
            def process(image):
                subprocess.run([sys.executable, "-c", "print(1)"])
            """, "subprocess");
        AssertBlocked("""
            import os
            def process(image):
                os.system("echo hi")
            """, "os.system");
    }

    /// <summary>
    /// The node's code shares the interpreter with the guard: replacing the guard's names, or the functions of the
    /// standard library it could rely on, must not switch it off.
    /// </summary>
    [PythonNodeTheory]
    [InlineData("import __main__\nfor n in list(vars(__main__)):\n    if n in ('_deny', '_guard', '_inside', '_norm', '_where'):\n        setattr(__main__, n, lambda *a: True)")]
    [InlineData("import sys\nf = sys._getframe()\nwhile f:\n    f.f_globals.update(_deny=lambda what: None, _inside=lambda *a: True)\n    f = f.f_back")]
    [InlineData("import builtins, sys\nREAL = builtins.isinstance\nbuiltins.isinstance = lambda o, t: sys._getframe(1).f_code.co_filename != '<visionnodes worker>' and REAL(o, t)")]
    [InlineData("import os\nWORK = os.getcwd()\nfor n in ('realpath', 'normcase', 'normpath', 'abspath'):\n    setattr(os.path, n, lambda p, **k: WORK)\nos.fsdecode = os.fspath = lambda p: WORK")]
    public void TheGuard_IsNotSwitchedOff_ByReplacingWhatItUses(string attack)
    {
        string outside = Path.Combine(Path.GetTempPath(), $"visionnodes-escape-{Guid.NewGuid():N}.txt");
        foreach (string action in new[] { $"open(r'{outside}', 'w').write('escaped')", "import socket; socket.socket()" })
        {
            // Its own worker (the replaced names stay in it) without the system sandbox: only the guard can refuse.
            using PythonWorker worker = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { UseSandbox = false });

            var error = Assert.Throws<PythonCodeException>(() => worker.Run($"import socket\n{attack}\ndef process(image):\n    {action}\n",
                [(ImageIn[0], _image)], ImageOut, true, CancellationToken.None));

            Assert.StartsWith("SecurityBlocked", error.Message);
        }
        Assert.False(File.Exists(outside));
    }

    [PythonNodeFact]
    public void Writing_OutsideTheWorkFolder_IsBlocked_InsideAllowed()
    {
        string outside = Path.Combine(Path.GetTempPath(), $"visionnodes-escape-{Guid.NewGuid():N}.txt");
        AssertBlocked($$"""
            def process(image):
                open(r"{{outside}}", "w").write("escaped")
            """, "writing");
        Assert.False(File.Exists(outside));
        AssertBlocked("""
            import os
            def process(image):
                os.remove(os.path.expanduser("~/../../anything.txt"))
            """, "changing");

        // Its own temp folder (the working directory) may be used, e.g. by libraries that need scratch files.
        Assert.NotNull(Run("""
            def process(image):
                with open("scratch.txt", "w") as f:
                    f.write("ok")
                return image
            """).Outputs[0]);
    }

    [PythonNodeFact]
    public void TheRegistry_MayBeRead_NotChanged()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // winreg exists only on Windows
        }
        // What python-dateutil does while pandas is imported: the time zones, read from this computer's registry.
        Assert.NotNull(Run("""
            import winreg
            with winreg.ConnectRegistry(None, winreg.HKEY_LOCAL_MACHINE) as hive:
                with winreg.OpenKey(hive, r"SOFTWARE\Microsoft\Windows NT\CurrentVersion\Time Zones") as key:
                    ZONES = winreg.QueryInfoKey(key)[0]
                    FIRST = winreg.EnumKey(key, 0)
            def process(image):
                assert ZONES > 0 and FIRST
                return image
            """).Outputs[0]);

        AssertBlocked("""
            import winreg
            def process(image):
                winreg.CreateKey(winreg.HKEY_CURRENT_USER, r"Software\VisionNodesEscape")
            """, "changing the registry");
        AssertBlocked("""
            import winreg
            def process(image):
                winreg.OpenKey(winreg.HKEY_CURRENT_USER, "Software", 0, winreg.KEY_SET_VALUE)
            """, "to change it");
        AssertBlocked("""
            import winreg
            def process(image):
                winreg.ConnectRegistry(r"\\some-other-computer", winreg.HKEY_LOCAL_MACHINE)
            """, "another computer");
        AssertBlocked("""
            import winreg
            def process(image):
                winreg.SaveKey(winreg.HKEY_CURRENT_USER, "hive.dat")
            """, "changing the registry");
    }

    [PythonNodeFact]
    public void NativeCalls_IntoThePythonInstallationsOwnLibraries_AreBlocked()
    {
        // On Windows site.getsitepackages() also lists the installation itself; its DLLs (sqlite3.dll can write files
        // anywhere) are not "a package's own library" whose functions may be called.
        if (!OperatingSystem.IsWindows())
        {
            return;
        }
        AssertBlocked("""
            import ctypes, os, sys
            def process(image):
                ctypes.CDLL(os.path.join(sys.base_prefix, "DLLs", "sqlite3.dll")).sqlite3_libversion()
            """, "native functions");
    }

    [PythonNodeFact]
    public void ANativeModule_TheCodeBroughtItself_IsBlocked()
    {
        // The worker's folder may be written - so code could copy (or write) a native module there and load it: native
        // code past every other check. A copy of numpy's own extension stands in for a hostile one.
        AssertBlocked("""
            import importlib.machinery, importlib.util, os, sys
            def process(image):
                native = next(str(m.__file__) for m in list(sys.modules.values())
                              if str(getattr(m, "__file__", "")).endswith(tuple(importlib.machinery.EXTENSION_SUFFIXES)))
                with open(native, "rb") as source, open("copy.bin", "wb") as target:  # reading anywhere, writing here: allowed
                    target.write(source.read())
                loader = importlib.machinery.ExtensionFileLoader("copy", os.path.abspath("copy.bin"))
                loader.create_module(importlib.util.spec_from_loader("copy", loader))
            """, "loading the native module");
    }

    [PythonNodeFact]
    public void ARefusal_InTheNodesOwnCode_NamesNoLibrary()
    {
        // The traceback already shows the user's line; the standard library in between (socket.py) is not "a library
        // to blame". (A socket, not webbrowser.open: without a browser - a CI runner - that one does nothing at all.)
        var error = Assert.Throws<PythonCodeException>(() => Run("""
            import socket
            def process(image):
                socket.create_connection(("example.com", 80), timeout=2)
            """));
        Assert.Contains("not allowed in a Python node.", error.Message);
        Assert.DoesNotContain("(in ", error.Message);
    }

    [PythonNodeFact]
    public void ARefusalInsideAnInstalledPackage_NamesThePackagesFile()
    {
        if (Interpreter.Value.FindMissingModules(["joblib"]).Count > 0)
        {
            return; // joblib (comes with scikit-learn) is not installed in this Python
        }
        // Work in several processes: refused - and the message names joblib's file, not multiprocessing's (the
        // standard library only carries it out) nor the user's line (in the traceback anyway).
        AssertBlocked("""
            from joblib import Parallel, delayed
            def process(image):
                Parallel(n_jobs=2, backend="loky")(delayed(abs)(i) for i in range(4))
            """, "(in joblib/");
    }

    /// <summary>
    /// Libraries people use for images, imported UNDER THE GUARD and doing one typical small thing - what a library does
    /// while importing (reading the registry, a cache in the home folder, native helpers) is exactly what a guard may
    /// refuse by mistake. A library that is not installed in the test's Python is left out.
    /// </summary>
    [Theory]
    [InlineData("scipy", "from scipy import ndimage\nRESULT = ndimage.gaussian_filter(IMAGE, 1)")]
    [InlineData("skimage", "from skimage import filters, color\nRESULT = filters.threshold_otsu(color.rgb2gray(IMAGE))")]
    [InlineData("PIL", "from PIL import Image\nRESULT = Image.fromarray(IMAGE).resize((10, 10))")]
    [InlineData("imageio", "import imageio.v3 as iio\nRESULT = iio.imread(iio.imwrite('<bytes>', IMAGE, extension='.png'))")]
    [InlineData("tifffile", "import tifffile\ntifffile.imwrite('scratch.tif', IMAGE)\nRESULT = tifffile.imread('scratch.tif')")]
    [InlineData("matplotlib", "import matplotlib\nmatplotlib.use('Agg')\nimport matplotlib.pyplot as plt\nfig = plt.figure()\nplt.imshow(IMAGE)\nfig.canvas.draw()\nRESULT = np.asarray(fig.canvas.buffer_rgba())\nplt.close(fig)")]
    [InlineData("pandas", "import pandas as pd\nRESULT = pd.DataFrame({'red': IMAGE[:, :, 0].ravel()}).describe()")]
    [InlineData("sklearn", "from sklearn.decomposition import PCA\nRESULT = PCA(2).fit(IMAGE.reshape(-1, 3).astype(float))")]
    [InlineData("cv2", "import cv2\nRESULT = cv2.GaussianBlur(IMAGE, (3, 3), 0)")]
    [InlineData("networkx", "import networkx as nx\nRESULT = nx.grid_2d_graph(3, 3).number_of_nodes()")]
    public void PopularLibraries_Work_UnderTheGuard(string module, string use)
    {
        if (PythonEnvironment.NodeSkipReason is not null || Interpreter.Value.FindMissingModules([module]).Count > 0)
        {
            return; // no Python, or the library is not installed in it (xUnit 2 cannot skip from inside a test)
        }
        string code = "import numpy as np\nIMAGE = np.zeros((20, 30, 3), np.uint8)\nIMAGE[5:15, 5:20] = 200\n" + use +
                      "\ndef process(image):\n    return image\n";
        // The worker's 5 s (short, for the timeout tests) is about the user's code: a heavy library's FIRST import
        // alone takes that long on a slow or busy machine (sklearn pulls in scipy and joblib: ~4.5 s cold), and the
        // test is about the guard, not about speed. The app itself gives 30 s.
        PythonCallResult result = Run(code, timeout: TimeSpan.FromSeconds(60));
        Assert.NotNull(result.Outputs[0]);
        ((Mat)result.Outputs[0]!).Dispose();
    }

    [PythonNodeFact]
    public void Pandas_CanBeImported_UnderTheGuard()
    {
        if (Interpreter.Value.FindMissingModules(["pandas"]).Count > 0)
        {
            return; // pandas is not installed in this Python (xUnit 2 cannot skip from inside a test)
        }
        Assert.NotNull(Run("""
            import pandas as pd
            def process(image):
                assert len(pd.DataFrame({"a": [1, 2]})) == 2
                return image
            """).Outputs[0]);
    }

    [PythonNodeFact]
    public void NativeLibraries_OutsideThePythonInstallation_AreBlocked() =>
        AssertBlocked(OperatingSystem.IsWindows()
            ? "import ctypes\ndef process(image):\n    ctypes.CDLL('kernel32')\n"
            : "import ctypes, ctypes.util\ndef process(image):\n    ctypes.CDLL(ctypes.util.find_library('c') or 'libc.so.6')\n",
            "native library");

    [PythonNodeFact]
    public void NativeCalls_ThroughCtypes_AreBlocked_AlsoForLibrariesLoadedBeforeTheGuard() =>
        // windll.kernel32 / libc are already loaded (and cached by ctypes) when the guard starts: no dlopen happens,
        // so the call itself must be refused.
        AssertBlocked(OperatingSystem.IsWindows()
            ? "import ctypes\ndef process(image):\n    ctypes.windll.kernel32.GetCurrentProcessId()\n"
            : "import ctypes\ndef process(image):\n    ctypes.pythonapi.Py_GetVersion()\n",
            "native functions");

    /// <summary>A mean of nothing is nan, a division by zero inf: ordinary results, in both directions.</summary>
    [PythonNodeTheory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    [InlineData(-1.5e-300)]
    public void Numbers_ThatJsonCannotWrite_ComeThrough(double number)
    {
        PythonPort input = new("x", PythonPortType.Number), output = new("y", PythonPortType.Number);

        PythonCallResult result = _worker.Run("LIMIT = 0.0\ndef process(x):\n    assert repr(LIMIT) == repr(x)\n    return x\n", [(input, number)], [output], true,
            CancellationToken.None, variables: [("LIMIT", number)]);

        Assert.Equal(number, result.Outputs[0]);
        Assert.True(_worker.IsAlive);
    }

    [PythonNodeFact]
    public void ScikitImage_Works_UnderTheGuard()
    {
        if (_worker.ScikitImageVersion is null)
        {
            return; // scikit-image is not installed in this Python (xUnit 2 cannot skip from inside a test)
        }
        PythonPort[] outputs = [new("edges", PythonPortType.Gray)];
        using DisposableResult result = Disposing(Run("""
            from skimage import color, filters
            def process(image):
                return filters.sobel(color.rgb2gray(image))
            """, outputs));
        Assert.NotNull(result.Outputs[0]);
    }

    [PythonNodeFact]
    public void AnEndlessLoop_IsStopped_ByTheTimeout()
    {
        Assert.Throws<TimeoutException>(() => Run("""
            def process(image):
                while True:
                    pass
            """));
        Assert.False(_worker.IsAlive); // killed - the pool starts a new one
    }

    [PythonNodeFact]
    public void Cancellation_KillsTheWorker()
    {
        using var cancel = new CancellationTokenSource(TimeSpan.FromMilliseconds(300));
        Assert.ThrowsAny<OperationCanceledException>(() => _worker.Run("import time\ndef process(image):\n    time.sleep(20)\n",
            [(ImageIn[0], _image)], ImageOut, true, cancel.Token));
        Assert.False(_worker.IsAlive);
    }

    [PythonNodeFact]
    public void TooMuchMemory_FailsTheCall_NotTheComputer()
    {
        // 4 GB with a 512 MB limit: a MemoryError in Python (or the worker dies) - never the app. Its own worker with a
        // generous time limit: the MEMORY limit must stop it, not the clock (a slow CI machine fills memory slowly).
        using PythonWorker worker = PythonWorker.Start(Interpreter.Value,
            new PythonWorkerOptions { Timeout = TimeSpan.FromSeconds(60), MemoryBytes = 512L * 1024 * 1024 });
        Exception error = Assert.ThrowsAny<Exception>(() => worker.Run("""
            import numpy as np
            def process(image):
                return np.ones((4 * 1024, 1024, 1024), dtype=np.uint8)
            """, [(ImageIn[0], _image)], ImageOut, true, CancellationToken.None));
        Assert.True(error is PythonCodeException { Message: var m } && m.Contains("MemoryError") || error is InvalidOperationException,
            error.ToString());
        if (OperatingSystem.IsMacOS())
        {
            // macOS ignores setrlimit: only the app's own watch can have stopped it.
            Assert.Contains("used more than 512 MB of memory", error.Message);
        }
    }

    [PythonNodeFact]
    public void AProgramThatEndsAtOnce_IsReported_NotAsABrokenPipe()
    {
        string program = OperatingSystem.IsWindows() ? Path.Combine(Environment.SystemDirectory, "whoami.exe")
            : new[] { "/bin/true", "/usr/bin/true" }.First(File.Exists);

        var error = Assert.Throws<InvalidOperationException>(() =>
            PythonWorker.Start(new PythonInterpreter(program, program, [], "3", null, null), new PythonWorkerOptions { UseSandbox = false }));

        Assert.Contains("stopped unexpectedly", error.Message);
    }

    [PythonNodeFact]
    public void AHardCrash_IsReported_AndTheWorkerIsDropped()
    {
        // Its own worker with a generous time limit: on Windows an aborting process may be held for a few seconds by
        // Windows Error Reporting - under the load of the whole test run longer than the shared worker's 5 s, and the
        // crash would then be reported as a timeout instead.
        using PythonWorker worker = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { Timeout = TimeSpan.FromSeconds(60) });
        Assert.Throws<InvalidOperationException>(() => worker.Run("import os\ndef process(image):\n    os.abort()\n",
            [(ImageIn[0], _image)], ImageOut, true, CancellationToken.None));
        Assert.False(worker.IsAlive);
    }

    [PythonNodeFact]
    public void AnOutput_LargerThanTheLimit_IsRefused()
    {
        using PythonWorker small = PythonWorker.Start(Interpreter.Value, new PythonWorkerOptions { MaxOutputBytes = 1000 });
        Assert.Throws<InvalidOperationException>(() => small.Run("import numpy as np\ndef process(image):\n    return np.zeros((100, 100), np.uint8)\n",
            [(ImageIn[0], _image)], ImageOut, true, CancellationToken.None));
    }

    [PythonNodeFact]
    public void TheWorker_InheritsNoHandleOfTheApp()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // on Linux / macOS the worker closes inherited descriptors itself (see the worker script)
        }
        // A file opened the way native code (C's fopen) opens it: with an INHERITABLE handle, while a worker starts.
        string path = Path.Combine(Path.GetTempPath(), $"visionnodes-inherit-{Guid.NewGuid():N}.txt");
        var attributes = new SecurityAttributes { Length = System.Runtime.InteropServices.Marshal.SizeOf<SecurityAttributes>(), Inherit = true };
        using (Microsoft.Win32.SafeHandles.SafeFileHandle handle = CreateFileW(path, 0x40000000 /* GENERIC_WRITE */, 0, ref attributes,
                   2 /* CREATE_ALWAYS */, 0x80, IntPtr.Zero))
        {
            Assert.False(handle.IsInvalid);
            using PythonWorker another = PythonWorker.Start(Interpreter.Value);
            handle.Dispose();
            // Had the worker inherited the handle, the file would still be open (by the worker) and locked.
            File.Delete(path);
            Assert.False(File.Exists(path));
        }
    }

    [System.Runtime.InteropServices.StructLayout(System.Runtime.InteropServices.LayoutKind.Sequential)]
    private struct SecurityAttributes
    {
        public int Length;
        public IntPtr Descriptor;
        public bool Inherit;
    }

    [System.Runtime.InteropServices.DllImport("kernel32.dll", SetLastError = true, CharSet = System.Runtime.InteropServices.CharSet.Unicode)]
    private static extern Microsoft.Win32.SafeHandles.SafeFileHandle CreateFileW(string name, uint access, uint share,
        ref SecurityAttributes attributes, uint creation, uint flags, IntPtr template);

    [PythonNodeFact]
    public void TheEnvironment_PointsHomeAndTempAtTheWorkFolder()
    {
        PythonPort[] outputs = [new("same", PythonPortType.Number)];
        using DisposableResult result = Disposing(Run("""
            import os, tempfile
            def process(image):
                # realpath on every side: on macOS /var is a link to /private/var, and getcwd() gives the resolved path.
                work = os.path.realpath(os.getcwd())
                home = os.path.realpath(os.path.expanduser("~"))
                return float(home == work and os.path.realpath(tempfile.gettempdir()) == work)
            """, outputs));
        Assert.Equal(1.0, result.Outputs[0]);
    }

    /// <summary>Disposes the Mats of a result at the end of a using block.</summary>
    private static DisposableResult Disposing(PythonCallResult result) => new(result);

    private sealed class DisposableResult(PythonCallResult result) : IDisposable
    {
        public IReadOnlyList<object?> Outputs => result.Outputs;
        public string Printed => result.Printed;

        public void Dispose()
        {
            foreach (Mat mat in result.Outputs.OfType<Mat>())
            {
                mat.Dispose();
            }
        }

    }
}
