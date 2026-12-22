namespace VisionNodes.Core.Scripting;

/// <summary>
/// The Python side of a worker process: started as <c>python -I -B -c &lt;this code&gt; ...</c>. Kept as a C# string
/// (like the Python export's helpers) - no file next to the app that could be edited, nothing to deploy separately.
/// </summary>
/// <remarks>
/// <para>Order matters - everything that needs freedom happens BEFORE the audit hook is installed:</para>
/// <list type="number">
/// <item>take the real stdin / stdout for the protocol only, and point descriptors 0 and 1 elsewhere: neither a print()
/// of the user's code nor a C library writing to stdout can corrupt (or read) the protocol;</item>
/// <item>limits (memory via setrlimit where the OS has it), a watchdog that ends the worker when the app is gone;</item>
/// <item>import numpy (and only it) while everything is still allowed;</item>
/// <item>install the audit hook (PEP 578). From here on, network, new processes, native libraries outside the Python
/// installation and writes outside the worker's temp folder raise PermissionError. A hook cannot be removed, and what
/// it uses is out of the reach of an ordinary assignment - but it lives in the same interpreter as the node's code:
/// code written to defeat it (through frames, gc or native code) can. It stops mistakes and careless code; the
/// boundary is the system sandbox (see the help page).</item>
/// </list>
/// <para>
/// Protocol (both directions): uint32 length + UTF-8 JSON header, then for every array in the header: uint64 length +
/// its raw bytes (C order). Requests: {"op": "run", ...}. The worker answers every request with one message.
/// </para>
/// </remarks>
internal static class PythonWorkerScript
{
    /// <summary>
    /// The only code on the command line: reads the real worker script (<see cref="Code"/>) from stdin and runs it.
    /// os.read, not sys.stdin: a buffered reader could swallow bytes of the protocol that follows.
    /// </summary>
    public const string Stub = """
        import os, struct
        def _r(n):
            b = b""
            while len(b) < n:
                c = os.read(0, n - len(b))
                if not c:
                    raise SystemExit(0)
                b += c
            return b
        exec(compile(_r(struct.unpack("<I", _r(4))[0]).decode("utf-8"), "<visionnodes worker>", "exec"))
        """;

    /// <summary>
    /// The worker's script: the guard, the protocol, the user's code - with <see cref="Conversions"/> in it, the part an
    /// exported script shares.
    /// </summary>
    public const string Code = CodeStart + "\n" + Conversions + "\n" + CodeEnd;

    /// <summary>
    /// How a Python node's values become what process() gets, and what it returns becomes the port's type. ONE text for
    /// the worker and for the exported script (PythonHelpers "_python_node"), so both convert exactly alike.
    /// </summary>
    public const string Conversions = """"
def _node_input(array, kind, rgb):
    """An input array as process() gets it: a mask as bool, colour in RGB(A) order when rgb is on."""
    if kind == "Mask":
        return array > 0
    if rgb and array.ndim == 3 and array.shape[2] in (3, 4):
        array = np.ascontiguousarray(array[:, :, [2, 1, 0, 3][:array.shape[2]]])  # BGR(A) -> RGB(A)
    return array

def _to_uint8(array):
    if array.dtype == np.bool_:
        return np.where(array, 255, 0).astype(np.uint8)
    if np.issubdtype(array.dtype, np.floating):
        scaled = array * 255.0 if array.size == 0 or np.nanmax(array) <= 1.0 else array
        return np.clip(np.rint(np.nan_to_num(scaled)), 0, 255).astype(np.uint8)
    return np.clip(array, 0, 255).astype(np.uint8)

def _node_output(value, kind, name, rgb):
    """One returned value -> None, a float (Number) or a contiguous array of the port's type (BGR(A) colour)."""
    if value is None:
        return None
    if kind == "Number":
        return float(value)
    array = np.asarray(value)
    if array.ndim == 3 and array.shape[2] == 1:
        array = array[:, :, 0]
    if kind == "Labels":
        if array.ndim != 2:
            raise ValueError(f"Output '{name}' (Labels) must be a 2-D array, got shape {array.shape}.")
        array = array.astype(np.int32)
    elif kind == "Mask":
        if array.ndim != 2:
            raise ValueError(f"Output '{name}' (Mask) must be a 2-D array, got shape {array.shape}.")
        array = np.where(array > (0.5 if np.issubdtype(array.dtype, np.floating) else 0), 255, 0).astype(np.uint8)
    else:
        array = _to_uint8(array)
        if kind == "Gray" and array.ndim != 2:
            raise ValueError(f"Output '{name}' (Gray) must be a 2-D array, got shape {array.shape}.")
        if array.ndim == 3:
            if array.shape[2] not in (3, 4):
                raise ValueError(f"Output '{name}' has {array.shape[2]} channels; an image has 1, 3 or 4.")
            if rgb:
                array = array[:, :, [2, 1, 0, 3][:array.shape[2]]]  # RGB(A) -> BGR(A)
        elif array.ndim != 2:
            raise ValueError(f"Output '{name}' must be a 2-D or 3-D array, got shape {array.shape}.")
    return np.ascontiguousarray(array)

def _node_results(result, names):
    """What process() returned -> one value per output: the value itself, a tuple / list in order, or a dict by name."""
    if len(names) == 1:
        return [result]
    if isinstance(result, dict):
        return [result.get(n) for n in names]
    values = list(result) if isinstance(result, (tuple, list)) else [result]
    if len(values) != len(names):
        raise ValueError(f"process() returned {len(values)} values for {len(names)} outputs.")
    return values
"""";

    private const string CodeStart = """"
import builtins, io, json, os, struct, sys, threading, time, traceback, contextlib, hashlib, site, types

# ---- 0. nothing inherited from the app: on Linux / macOS close every descriptor but stdin, stdout and stderr ----
# (a native library of the app may have had a file open while this process was started; on Windows the app passes
# an explicit handle list instead)
if os.name == "posix":
    try:
        _max_fd = min(os.sysconf("SC_OPEN_MAX"), 65536)
    except (ValueError, OSError):
        _max_fd = 4096
    os.closerange(3, _max_fd)

# ---- 1. the protocol channel: the real stdin / stdout, nobody else's ----
_proto_in = os.fdopen(os.dup(0), "rb", buffering=0)
_proto_out = os.fdopen(os.dup(1), "wb", buffering=0)
# stdin becomes an empty pipe (reading it ends at once) - not the null device: inside a Windows AppContainer on some
# systems (Windows Server) "nul" may not be opened at all.
_empty_read, _empty_write = os.pipe()
os.close(_empty_write)
os.dup2(_empty_read, 0)  # the user's code reads nothing from the app
os.close(_empty_read)
os.dup2(2, 1)            # anything printed by C code goes to stderr, never into the protocol
sys.stdin = open(0, "r", closefd=False)
sys.stdout = sys.stderr

_args = dict(zip(sys.argv[1::2], sys.argv[2::2]))
WORK_DIR = os.path.realpath(_args.get("--workdir", os.getcwd()))
PARENT = int(_args.get("--parent", "0"))
MEMORY_MB = int(_args.get("--memory-mb", "0"))
GUARD = _args.get("--guard", "1") != "0"  # "0" only in the app's own tests of the system sandbox
# A venv's site-packages when the app started the venv's BASE interpreter directly (on Windows a venv's python.exe is
# a launcher that starts a second process - which a job limited to one process would refuse).
EXTRA_SITES = [d for d in _args.get("--site", "").split(os.pathsep) if d]
for _dir in EXTRA_SITES:
    site.addsitedir(_dir)
os.chdir(WORK_DIR)

def _read_exact(n):
    data = bytearray()
    while len(data) < n:
        chunk = _proto_in.read(n - len(data))
        if not chunk:
            os._exit(0)  # the app closed the pipe: nothing more to do
        data.extend(chunk)
    return bytes(data)

def _receive():
    (length,) = struct.unpack("<I", _read_exact(4))
    header = json.loads(_read_exact(length).decode("utf-8"))
    blobs = []
    for _ in range(header.get("blobs", 0)):
        (size,) = struct.unpack("<Q", _read_exact(8))
        blobs.append(_read_exact(size))
    return header, blobs

def _send(header, blobs=()):
    header = dict(header, blobs=len(blobs))
    data = json.dumps(header).encode("utf-8")
    parts = [struct.pack("<I", len(data)), data]
    for blob in blobs:
        parts.append(struct.pack("<Q", len(blob)))
        parts.append(blob)
    _proto_out.write(b"".join(parts))

# ---- 2. limits and a watchdog ----
if MEMORY_MB > 0:
    try:
        import resource  # not on Windows: there the app puts the worker into a Job Object with a memory limit
        limit = MEMORY_MB * 1024 * 1024
        resource.setrlimit(resource.RLIMIT_AS, (limit, limit))
    except Exception:
        pass  # e.g. macOS refuses RLIMIT_AS: the app's timeout and output limits still apply

def _watchdog():
    # The app is gone (crashed, killed): end too, also while the user's code is busy in a loop.
    while True:
        time.sleep(1.0)
        if PARENT and os.getppid() != PARENT:
            os._exit(3)
threading.Thread(target=_watchdog, daemon=True).start()

# ---- 3. what may be needed, loaded while everything is allowed ----
import numpy as np
try:
    import skimage
    SKIMAGE = skimage.__version__
except Exception:
    SKIMAGE = None

# ---- 4. the guard ----
def _private_copy(module):
    """A module's names with its functions rebound to them: replacing the module's functions later does not reach these."""
    function = type(_private_copy)
    names = dict(vars(module), os=types.SimpleNamespace(**vars(os)), __builtins__=dict(vars(builtins)))
    for name, value in vars(module).items():
        if type(value) is function and value.__globals__ is vars(module):
            copy = function(value.__code__, names, value.__name__, value.__defaults__, value.__closure__)
            copy.__kwdefaults__ = value.__kwdefaults__
            names[name] = copy
    return names

def _make_guard():
    # The node's code runs in the same interpreter: it can assign to this script's globals, to builtins and to the
    # standard library's modules. So everything the guard uses is a local of this function (or a private copy).
    any_, getattr_, isinstance_, len_, Exception_ = any, getattr, isinstance, len, Exception
    bytes_, int_, list_, str_ = bytes, int, list, str
    fspath, frame_, PathLike, sep = os.fspath, sys._getframe, os.PathLike, os.sep
    encoding, errors = sys.getfilesystemencoding(), sys.getfilesystemencodeerrors()
    paths = _private_copy(os.path)
    realpath, normcase, normpath, basename = paths["realpath"], paths["normcase"], paths["normpath"], paths["basename"]

    def text(path):
        path = fspath(path)
        return path if isinstance_(path, str_) else path.decode(encoding, errors)

    def norm(path):
        return normcase(realpath(path))

    LIB_ROOTS = tuple({norm(p) for p in [sys.prefix, sys.base_prefix, sys.exec_prefix, *site.getsitepackages(), *EXTRA_SITES] if p})
    # Only the folders installed packages live in. On Windows site.getsitepackages() also returns the installation itself
    # (C:\...\Python312, with the standard library and DLLs\sqlite3.dll...): that must not count as "a package's own".
    SITE_ROOTS = tuple({norm(p) for p in [*site.getsitepackages(), *EXTRA_SITES]
                        if p and basename(normpath(p)).lower() in ("site-packages", "dist-packages")})
    WORK = (norm(WORK_DIR),)

    def inside(path, roots):
        try:
            path = norm(text(path))
        except Exception_:
            return False
        for root in roots:
            if path == root or path.startswith(root.rstrip(sep) + sep):
                return True
        return False

    BLOCKED = ("socket.", "subprocess.", "os.system", "os.exec", "os.posix_spawn", "os.spawn", "os.fork", "os.forkpty",
               "os.startfile", "os.kill", "os.killpg", "pty.", "_winapi.", "msvcrt.", "webbrowser.",
               "urllib.", "http.", "ftplib.", "smtplib.", "poplib.", "imaplib.", "nntplib.", "telnetlib.", "sqlite3.")
    NETWORK = ("socket.", "urllib.", "http.", "ftplib.", "smtplib.", "poplib.", "imaplib.", "nntplib.", "telnetlib.")
    PATH_EVENTS = frozenset({"os.remove", "os.rmdir", "os.mkdir", "os.rename", "os.chmod", "os.chown", "os.truncate", "os.utime",
                             "os.link", "os.symlink", "shutil.rmtree", "shutil.copyfile", "shutil.copytree", "shutil.copymode",
                             "shutil.copystat", "shutil.chown", "shutil.make_archive", "shutil.unpack_archive"})
    WRITE_FLAGS = os.O_WRONLY | os.O_RDWR | os.O_CREAT | os.O_APPEND | os.O_TRUNC

    class SecurityBlocked(PermissionError):
        pass

    def where():
        # The installed package that did the refused thing - "import pandas" alone does not say that python-dateutil,
        # deep inside, touched the registry. The nearest frame in site-packages, going up from the refused call: the
        # standard library in between (ctypes, multiprocessing) only carries it out for that package. Nothing when the
        # node's own code is reached first: then the traceback already shows the line.
        # Frames: 0 where, 1 deny, 2 a checker (guard / registry), then up to the caller of the audited function.
        frame = frame_(2)
        own = frame.f_code.co_filename
        while frame is not None:
            name = frame.f_code.co_filename
            if name == "<node code>":
                return ""
            if name != own and inside(name, SITE_ROOTS):
                name = name.replace("\\", "/")
                name = name.split("site-packages/")[-1] if "site-packages/" in name else basename(name)
                return f" (in {name}, line {frame.f_lineno})"
            frame = frame.f_back
        return ""

    def deny(what):
        raise SecurityBlocked(f"VisionNodes: {what} is not allowed in a Python node{where()}.")

    # The Windows registry: READING the local one is allowed - libraries do it while importing (python-dateutil reads the
    # time zones, so pandas could not be imported at all otherwise). Changing it, another computer's registry, and saving
    # or loading whole hives stay refused. (The system sandbox refuses registry writes too: Low Integrity and AppContainer.)
    REGISTRY_READ = frozenset({"winreg.EnumKey", "winreg.EnumValue", "winreg.QueryInfoKey", "winreg.QueryValue",
                               "winreg.QueryReflectionKey", "winreg.ExpandEnvironmentStrings", "winreg.OpenKey/result",
                               "winreg.PyHKEY.Detach"})
    # Rights a key may be opened with: KEY_READ (= KEY_EXECUTE), the 32 / 64-bit views, GENERIC_READ. Anything else
    # (KEY_SET_VALUE, KEY_CREATE_SUB_KEY, DELETE, WRITE_DAC, GENERIC_WRITE, MAXIMUM_ALLOWED...) means "to change it".
    KEY_READ_ONLY = 0x20019 | 0x0100 | 0x0200 | 0x80000000

    def registry(event, args):
        if event in REGISTRY_READ:
            return
        if event == "winreg.ConnectRegistry":
            if args and args[0] is None:  # None = this computer; a name = another one, over the network
                return
            deny("the registry of another computer")
        if event == "winreg.OpenKey":
            access = args[2] if len_(args) > 2 else 0x20019
            if isinstance_(access, int_) and access & ~KEY_READ_ONLY == 0:
                return
            deny("opening a registry key to change it")
        deny(f"'{event}' (changing the registry)")

    def guard(event, args):
        if event.startswith("winreg."):
            registry(event, args)
            return
        if event.startswith(BLOCKED):
            deny("network access" if event.startswith(NETWORK) else f"'{event}'")
        if event == "open":
            path, mode, flags = (list_(args) + [None, None, None])[:3]
            if isinstance_(path, int_):
                return
            writing = (isinstance_(mode, str_) and any_(c in mode for c in "wax+")) or (isinstance_(flags, int_) and flags & WRITE_FLAGS)
            if writing and not inside(path, WORK):
                deny(f"writing '{text(path)}' (only the node's temporary folder may be written)")
            return
        if event in PATH_EVENTS:
            for value in args:
                if isinstance_(value, (str_, bytes_, PathLike)) and not inside(value, WORK):
                    deny(f"changing '{text(value)}' (only the node's temporary folder may be changed)")
            return
        if event == "ctypes.dlopen":
            name = args[0] if args else None
            if name is not None and not inside(name, LIB_ROOTS):
                deny(f"loading the native library '{name}'")
        if event in ("ctypes.dlsym", "ctypes.dlsym/handle"):
            # Calls through ctypes raise no audit event at all - only LOOKING UP a function does. A library loaded
            # before the guard (ctypes keeps windll.kernel32 once something touched it) needs no new dlopen, so the
            # lookup is where native calls are stopped: only functions of packages' own libraries (site-packages)
            # may be looked up - never the operating system's, never Python's own C API.
            library = args[0] if event == "ctypes.dlsym" and args else None
            name = getattr_(library, "_name", None)
            if not (isinstance_(name, str_) and inside(name, SITE_ROOTS)):
                deny("calling native functions through ctypes")
        if event == "import" and args and str_(args[0]).split(".")[0] in ("cffi", "_cffi_backend"):
            deny(f"importing '{args[0]}' (native code)")
        if event == "import" and len_(args) > 1 and args[1] is not None and not inside(args[1], LIB_ROOTS):
            # A native module (.pyd / .so) is loaded: only this event carries its file (an ordinary import has None
            # there). From the installation or a package - fine; from anywhere else it is a native library the code
            # brought itself (e.g. written into its own folder and loaded with ExtensionFileLoader): native code that
            # no other check of this guard would ever see.
            deny(f"loading the native module '{text(args[1])}'")

    return guard

sys.dont_write_bytecode = True
if GUARD:
    sys.addaudithook(_make_guard())
del _make_guard, _private_copy

"""";

    private const string CodeEnd = """"
# ---- 5. running the user's code ----
_compiled = {}

def _function(code):
    key = hashlib.sha256(code.encode("utf-8")).hexdigest()
    if key not in _compiled:
        namespace = {"__name__": "visionnodes_user_code"}
        exec(compile(code, "<node code>", "exec"), namespace)
        function = namespace.get("process")
        if not callable(function):
            raise ValueError("The code must define a function: def process(...)")
        _compiled[key] = function
    return _compiled[key]

_VARIABLE_TYPES = {"float": float, "int": int, "bool": bool, "str": str}

def _variables(specs):
    return {name: _VARIABLE_TYPES[kind](value) for name, kind, value in specs}

def _to_python(spec, blob, rgb):
    kind = spec["kind"]
    if kind == "none":
        return None
    if kind == "number":
        return float(spec["value"])
    array = np.frombuffer(blob, dtype=spec["dtype"]).reshape(spec["shape"]).copy()
    return _node_input(array, spec.get("type"), rgb)

def _from_python(value, spec, rgb):
    value = _node_output(value, spec["type"], spec["name"], rgb)
    if value is None:
        return {"kind": "none"}, None
    if isinstance(value, float):
        # JSON has no nan / inf (json.dumps would write them all the same, as no other reader accepts): as text.
        return {"kind": "number", "value": value if np.isfinite(value) else repr(value)}, None
    return {"kind": "array", "dtype": value.dtype.str, "shape": list(value.shape)}, value.tobytes()

def _run(header, blobs, printed):
    rgb = header.get("rgb", True)
    inputs, index = {}, 0
    for spec in header["inputs"]:
        blob = None
        if spec["kind"] == "array":
            blob = blobs[index]
            index += 1
        inputs[spec["name"]] = _to_python(spec, blob, rgb)
    with contextlib.redirect_stdout(printed), contextlib.redirect_stderr(printed):
        function = _function(header["code"])
        # The panel's values of the code's declared variables: set in the module before every call (the module is
        # compiled once per code, its top-level code ran with the values written in it).
        function.__globals__.update(_variables(header.get("variables", [])))
        result = function(**inputs)
    outputs = header["outputs"]
    values = _node_results(result, [o["name"] for o in outputs])
    specs, out_blobs = [], []
    for value, spec in zip(values, outputs):
        out_spec, blob = _from_python(value, spec, rgb)
        specs.append(out_spec)
        if blob is not None:
            out_blobs.append(blob)
    return {"ok": True, "outputs": specs, "printed": printed.getvalue()[-20000:]}, out_blobs

_send({"ready": True, "python": sys.version.split()[0], "numpy": np.__version__, "skimage": SKIMAGE})
while True:
    request, request_blobs = _receive()
    printed = io.StringIO()  # out here: what was printed before an error is reported with the error too
    try:
        response, response_blobs = _run(request, request_blobs, printed)
    except BaseException as error:  # also SystemExit, KeyboardInterrupt from the user's code: report, keep serving
        lines = traceback.format_exception(type(error), error, error.__traceback__)
        # Only the user's frames: the worker's own lines are noise for the person reading the message.
        user = [l for l in lines if "<node code>" in l or not l.startswith("  File ")]
        response, response_blobs = {"ok": False, "error": f"{type(error).__name__}: {error}",
                                     "traceback": "".join(user)[-20000:], "printed": printed.getvalue()[-20000:]}, []
    _send(response, response_blobs)
"""";
}
