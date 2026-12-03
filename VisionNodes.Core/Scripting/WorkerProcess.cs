using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace VisionNodes.Core.Scripting;

/// <summary>
/// The worker's operating-system process: its three pipes, killing it, and - the reason this class exists - starting it
/// so that it inherits NOTHING of the app but those pipes.
/// </summary>
/// <remarks>
/// <para>
/// Process.Start with redirected streams lets the child inherit every inheritable handle of the app. .NET opens its
/// own files non-inheritable, but native libraries do not: OpenCV's fopen of an image being read at that moment ends
/// up open in the worker - the file stays locked, and the user's code holds a handle into the app's files. On Windows
/// the worker is therefore created with CreateProcess and an explicit handle list (only the three pipe ends), and it
/// joins the Job Object atomically at creation (no moment outside its limits). On Linux / macOS the worker's bootstrap
/// closes every inherited descriptor except its own as its first act.
/// </para>
/// </remarks>
internal abstract class WorkerProcess : IDisposable
{
    public abstract Stream Input { get; }

    public abstract Stream Output { get; }

    public abstract Stream Error { get; }

    public abstract bool HasExited { get; }

    /// <summary>The memory the process uses now, or null where it cannot be read for the worker itself.</summary>
    public virtual long? MemoryInUse => null;

    public abstract void Kill();

    public abstract void Dispose();

    /// <param name="sandbox">Windows only: LowIntegrity or AppContainer (anything else: the app's own level).</param>
    public static WorkerProcess Start(string executable, IReadOnlyList<string> arguments, string workDirectory,
        IReadOnlyDictionary<string, string> environment, WindowsJob? job, PythonSandboxKind sandbox) =>
        OperatingSystem.IsWindows()
            ? WindowsWorkerProcess.Launch(executable, arguments, workDirectory, environment, job!, sandbox)
            : UnixWorkerProcess.Launch(executable, arguments, workDirectory, environment);
}

/// <summary>Linux / macOS: System.Diagnostics.Process; the bootstrap closes inherited descriptors itself.</summary>
internal sealed class UnixWorkerProcess : WorkerProcess
{
    private readonly Process _process;

    private UnixWorkerProcess(Process process) => _process = process;

    public static UnixWorkerProcess Launch(string executable, IReadOnlyList<string> arguments, string workDirectory,
        IReadOnlyDictionary<string, string> environment)
    {
        var start = new ProcessStartInfo(executable)
        {
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = workDirectory
        };
        foreach (string argument in arguments)
        {
            start.ArgumentList.Add(argument);
        }
        start.Environment.Clear();
        foreach ((string name, string value) in environment)
        {
            start.Environment[name] = value;
        }
        return new UnixWorkerProcess(Process.Start(start) ?? throw new InvalidOperationException($"'{executable}' could not be started."));
    }

    public override Stream Input => _process.StandardInput.BaseStream;

    public override Stream Output => _process.StandardOutput.BaseStream;

    public override Stream Error => _process.StandardError.BaseStream;

    public override bool HasExited => _process.HasExited;

    /// <summary>
    /// The started process's own memory. Meaningful when it IS Python: directly, or under sandbox-exec (which replaces
    /// itself with Python, same process). Under bubblewrap it is bubblewrap's - Linux limits Python itself (setrlimit).
    /// </summary>
    /// <remarks>
    /// macOS: the "physical footprint" (what Activity Monitor shows as Memory, and what the system itself judges a
    /// process by) - NOT the resident size (WorkingSet64). macOS compresses memory, and compressed pages are no longer
    /// resident: an array of equal values (np.ones, np.zeros filled in) shrinks to almost nothing, so code could take
    /// gigabytes while its resident size stays below the limit. The footprint counts compressed pages at full size.
    /// </remarks>
    public override long? MemoryInUse
    {
        get
        {
            try
            {
                if (_process.HasExited)
                {
                    return null;
                }
                if (OperatingSystem.IsMacOS() && proc_pid_rusage(_process.Id, RusageInfoV2, out RusageInfo info) == 0)
                {
                    return (long)info.PhysFootprint;
                }
                _process.Refresh();
                return _process.WorkingSet64;
            }
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception or NotSupportedException)
            {
                return null;
            }
        }
    }

    private const int RusageInfoV2 = 2;

    /// <summary>struct rusage_info_v2 of macOS's sys/resource.h - only the fields up to the footprint are read.</summary>
    [StructLayout(LayoutKind.Sequential)]
    private struct RusageInfo
    {
        public ulong Uuid0, Uuid1; // uint8_t ri_uuid[16]
        public ulong UserTime, SystemTime, PkgIdleWakeups, InterruptWakeups, PageIns, WiredSize, ResidentSize;
        public ulong PhysFootprint;
        public ulong ProcStartAbsTime, ProcExitAbsTime, ChildUserTime, ChildSystemTime, ChildPkgIdleWakeups;
        public ulong ChildInterruptWakeups, ChildPageIns, ChildElapsedAbsTime, DiskIoBytesRead, DiskIoBytesWritten;
    }

    // libSystem on macOS (libproc's functions live there); never called on Linux.
    [DllImport("/usr/lib/libSystem.dylib")]
    private static extern int proc_pid_rusage(int pid, int flavor, out RusageInfo buffer);

    public override void Kill()
    {
        try
        {
            if (!_process.HasExited)
            {
                _process.Kill(entireProcessTree: true);
                _process.WaitForExit(5000);
            }
        }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
        {
            // Already gone.
        }
    }

    public override void Dispose()
    {
        Kill();
        _process.Dispose();
    }
}

/// <summary>Windows: CreateProcess with an explicit handle list and the Job Object given at creation.</summary>
[SupportedOSPlatform("windows")]
internal sealed class WindowsWorkerProcess : WorkerProcess
{
    private readonly SafeProcessHandle _process;
    private readonly FileStream _input, _output, _error;

    private WindowsWorkerProcess(SafeProcessHandle process, FileStream input, FileStream output, FileStream error)
    {
        _process = process;
        _input = input;
        _output = output;
        _error = error;
    }

    public override Stream Input => _input;

    public override Stream Output => _output;

    public override Stream Error => _error;

    public override bool HasExited => WaitForSingleObject(_process, 0) == 0; // WAIT_OBJECT_0: signalled = ended

    public override void Kill()
    {
        if (!_process.IsInvalid && !_process.IsClosed && !HasExited)
        {
            TerminateProcess(_process, 1);
            WaitForSingleObject(_process, 5000);
        }
    }

    public override void Dispose()
    {
        Kill();
        _input.Dispose();
        _output.Dispose();
        _error.Dispose();
        _process.Dispose();
    }

    public static WindowsWorkerProcess Launch(string executable, IReadOnlyList<string> arguments, string workDirectory,
        IReadOnlyDictionary<string, string> environment, WindowsJob job, PythonSandboxKind sandbox)
    {
        // Three pipes. The child's ends are inheritable (they must be, to be in the handle list), the app's are not.
        var inherit = new SECURITY_ATTRIBUTES { nLength = Marshal.SizeOf<SECURITY_ATTRIBUTES>(), bInheritHandle = true };
        CreatePipeOrThrow(out SafeFileHandle childIn, out SafeFileHandle appIn, ref inherit, parentWrites: true);
        CreatePipeOrThrow(out SafeFileHandle appOut, out SafeFileHandle childOut, ref inherit, parentWrites: false);
        CreatePipeOrThrow(out SafeFileHandle appErr, out SafeFileHandle childErr, ref inherit, parentWrites: false);

        IntPtr handles = IntPtr.Zero, jobs = IntPtr.Zero, attributes = IntPtr.Zero, environmentBlock = IntPtr.Zero;
        IntPtr capabilities = IntPtr.Zero, containerSid = IntPtr.Zero;
        SafeAccessTokenHandle? lowToken = null;
        try
        {
            // The ONLY handles the worker inherits: its stdin, stdout and stderr.
            handles = Marshal.AllocHGlobal(IntPtr.Size * 3);
            Marshal.WriteIntPtr(handles, 0, childIn.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size, childOut.DangerousGetHandle());
            Marshal.WriteIntPtr(handles, IntPtr.Size * 2, childErr.DangerousGetHandle());
            jobs = Marshal.AllocHGlobal(IntPtr.Size);
            Marshal.WriteIntPtr(jobs, 0, job.Handle);

            int attributeCount = sandbox == PythonSandboxKind.AppContainer ? 3 : 2;
            IntPtr size = IntPtr.Zero;
            InitializeProcThreadAttributeList(IntPtr.Zero, attributeCount, 0, ref size);
            attributes = Marshal.AllocHGlobal(size);
            Check(InitializeProcThreadAttributeList(attributes, attributeCount, 0, ref size), "InitializeProcThreadAttributeList");
            Check(UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_HANDLE_LIST, handles,
                IntPtr.Size * 3, IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute (handles)");
            Check(UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_JOB_LIST, jobs,
                IntPtr.Size, IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute (job)");
            if (sandbox == PythonSandboxKind.AppContainer)
            {
                // The container's identity and NO capabilities: no network, no libraries, no user folders.
                byte[] sid = new byte[WindowsAppContainer.Sid.BinaryLength];
                WindowsAppContainer.Sid.GetBinaryForm(sid, 0);
                containerSid = Marshal.AllocHGlobal(sid.Length);
                Marshal.Copy(sid, 0, containerSid, sid.Length);
                capabilities = Marshal.AllocHGlobal(Marshal.SizeOf<SECURITY_CAPABILITIES>());
                Marshal.StructureToPtr(new SECURITY_CAPABILITIES { AppContainerSid = containerSid }, capabilities, false);
                Check(UpdateProcThreadAttribute(attributes, 0, PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES, capabilities,
                    Marshal.SizeOf<SECURITY_CAPABILITIES>(), IntPtr.Zero, IntPtr.Zero), "UpdateProcThreadAttribute (AppContainer)");
            }

            var startup = new STARTUPINFOEX();
            startup.StartupInfo.cb = Marshal.SizeOf<STARTUPINFOEX>();
            startup.StartupInfo.dwFlags = STARTF_USESTDHANDLES;
            startup.StartupInfo.hStdInput = childIn.DangerousGetHandle();
            startup.StartupInfo.hStdOutput = childOut.DangerousGetHandle();
            startup.StartupInfo.hStdError = childErr.DangerousGetHandle();
            startup.lpAttributeList = attributes;

            // "NAME=value\0...\0\0", sorted by name as Windows expects.
            var block = new StringBuilder();
            foreach ((string name, string value) in environment.OrderBy(p => p.Key, StringComparer.OrdinalIgnoreCase))
            {
                block.Append(name).Append('=').Append(value).Append('\0');
            }
            block.Append('\0');
            environmentBlock = Marshal.StringToHGlobalUni(block.ToString());

            var commandLine = new StringBuilder(Quote(executable));
            foreach (string argument in arguments)
            {
                commandLine.Append(' ').Append(Quote(argument));
            }
            const uint flags = EXTENDED_STARTUPINFO_PRESENT | CREATE_NO_WINDOW | CREATE_UNICODE_ENVIRONMENT;
            PROCESS_INFORMATION info;
            if (sandbox == PythonSandboxKind.LowIntegrity)
            {
                // The same user, but marked "low": Windows refuses its writes to the user's files and registry.
                lowToken = WindowsSandbox.CreateLowIntegrityToken();
                Check(CreateProcessAsUserW(lowToken, executable, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags,
                    environmentBlock, workDirectory, ref startup, out info), $"CreateProcessAsUser('{executable}')");
            }
            else
            {
                Check(CreateProcessW(executable, commandLine, IntPtr.Zero, IntPtr.Zero, true, flags, environmentBlock,
                    workDirectory, ref startup, out info), $"CreateProcess('{executable}')");
            }
            CloseHandle(info.hThread);
            return new WindowsWorkerProcess(new SafeProcessHandle(info.hProcess, ownsHandle: true),
                new FileStream(appIn, FileAccess.Write, 1, isAsync: false),
                new FileStream(appOut, FileAccess.Read, 1, isAsync: false),
                new FileStream(appErr, FileAccess.Read, 1, isAsync: false));
        }
        catch
        {
            appIn.Dispose();
            appOut.Dispose();
            appErr.Dispose();
            throw;
        }
        finally
        {
            // The child's ends belong to the child now (or to nobody, after a failure): the app closes its copies, so
            // that the pipes report "ended" when the worker ends.
            childIn.Dispose();
            childOut.Dispose();
            childErr.Dispose();
            if (attributes != IntPtr.Zero)
            {
                DeleteProcThreadAttributeList(attributes);
                Marshal.FreeHGlobal(attributes);
            }
            Marshal.FreeHGlobal(handles);
            Marshal.FreeHGlobal(jobs);
            Marshal.FreeHGlobal(environmentBlock);
            Marshal.FreeHGlobal(capabilities);
            Marshal.FreeHGlobal(containerSid);
            lowToken?.Dispose();
        }
    }

    private static void CreatePipeOrThrow(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES inherit,
        bool parentWrites)
    {
        Check(CreatePipe(out read, out write, ref inherit, 0), "CreatePipe");
        // The app's end must not be inherited by anybody (also not by a later worker).
        SafeFileHandle appEnd = parentWrites ? write : read;
        Check(SetHandleInformation(appEnd, HANDLE_FLAG_INHERIT, 0), "SetHandleInformation");
    }

    /// <summary>One command-line argument as the Microsoft C runtime parses it back (quotes, backslashes before quotes).</summary>
    internal static string Quote(string argument)
    {
        if (argument.Length > 0 && argument.IndexOfAny([' ', '\t', '\n', '\v', '"']) < 0)
        {
            return argument;
        }
        var quoted = new StringBuilder("\"");
        int backslashes = 0;
        foreach (char c in argument)
        {
            if (c == '\\')
            {
                backslashes++;
                continue;
            }
            // Backslashes are literal unless they precede a quote: then each must be doubled, and the quote escaped.
            quoted.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes);
            backslashes = 0;
            quoted.Append(c);
        }
        quoted.Append('\\', backslashes * 2).Append('"'); // before the closing quote: doubled
        return quoted.ToString();
    }

    private static void Check(bool ok, string what)
    {
        if (!ok)
        {
            throw new Win32Exception(Marshal.GetLastWin32Error(), $"{what} failed.");
        }
    }

    private const uint EXTENDED_STARTUPINFO_PRESENT = 0x00080000;
    private const uint CREATE_NO_WINDOW = 0x08000000;
    private const uint CREATE_UNICODE_ENVIRONMENT = 0x00000400;
    private const int STARTF_USESTDHANDLES = 0x00000100;
    private const uint HANDLE_FLAG_INHERIT = 0x00000001;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_HANDLE_LIST = 0x00020002;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_JOB_LIST = 0x0002000D;
    private static readonly IntPtr PROC_THREAD_ATTRIBUTE_SECURITY_CAPABILITIES = 0x00020009;

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_CAPABILITIES
    {
        public IntPtr AppContainerSid;
        public IntPtr Capabilities;
        public uint CapabilityCount;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct SECURITY_ATTRIBUTES
    {
        public int nLength;
        public IntPtr lpSecurityDescriptor;
        public bool bInheritHandle;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct STARTUPINFO
    {
        public int cb;
        public IntPtr lpReserved, lpDesktop, lpTitle;
        public int dwX, dwY, dwXSize, dwYSize, dwXCountChars, dwYCountChars, dwFillAttribute, dwFlags;
        public short wShowWindow, cbReserved2;
        public IntPtr lpReserved2, hStdInput, hStdOutput, hStdError;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct STARTUPINFOEX
    {
        public STARTUPINFO StartupInfo;
        public IntPtr lpAttributeList;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_INFORMATION
    {
        public IntPtr hProcess, hThread;
        public int dwProcessId, dwThreadId;
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CreatePipe(out SafeFileHandle read, out SafeFileHandle write, ref SECURITY_ATTRIBUTES attributes, int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetHandleInformation(SafeHandle handle, uint mask, uint flags);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool InitializeProcThreadAttributeList(IntPtr list, int count, int flags, ref IntPtr size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool UpdateProcThreadAttribute(IntPtr list, uint flags, IntPtr attribute, IntPtr value, IntPtr size,
        IntPtr previous, IntPtr returnSize);

    [DllImport("kernel32.dll")]
    private static extern void DeleteProcThreadAttributeList(IntPtr list);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessW(string application, StringBuilder commandLine, IntPtr processAttributes,
        IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment, string currentDirectory,
        ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("advapi32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool CreateProcessAsUserW(SafeAccessTokenHandle token, string application, StringBuilder commandLine,
        IntPtr processAttributes, IntPtr threadAttributes, bool inheritHandles, uint flags, IntPtr environment,
        string currentDirectory, ref STARTUPINFOEX startupInfo, out PROCESS_INFORMATION processInformation);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(SafeProcessHandle process, uint exitCode);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern uint WaitForSingleObject(SafeProcessHandle handle, uint milliseconds);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr handle);
}
