using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using VisionNodes.App.Services;
using VisionNodes.Core.Help;
using VisionNodes.Core.Scripting;

namespace VisionNodes.App.ViewModels;

/// <summary>
/// Tools > Python nodes: the notice about the risks (confirmed once), the interpreter, the system sandbox (with the
/// AppContainer's consent on Windows) and the approvals of code. Everything is read from and written to the app's
/// <see cref="PythonRuntime"/>; this class only presents it.
/// </summary>
/// <remarks>
/// The slow steps - examining an interpreter (Python imports numpy) and changing folder permissions (inherited by
/// thousands of files) - run on a background thread; the window stays responsive and shows that it is busy.
/// </remarks>
public sealed partial class PythonSettingsViewModel : ViewModelBase, IDisposable
{
    private readonly PythonRuntime _runtime;
    private readonly IFileDialogService _files;
    private readonly IClipboardService _clipboard;
    private readonly IHelpService _help;
    private readonly Func<string, string, string, Task<bool>> _confirm;
    private readonly IReadOnlyList<string> _projectFolders;
    private (PythonSandboxKind Kind, string? Warning)? _sandbox; // read once per refresh: it reads folder permissions

    /// <param name="confirm">Asks a yes / no question (title, message, confirm button) - the dialog belongs to the view.</param>
    /// <param name="projectFolders">Folders of the recent projects: a venv inside them is found by "Find interpreters".</param>
    public PythonSettingsViewModel(PythonRuntime runtime, IFileDialogService files, IClipboardService clipboard, IHelpService help,
        Func<string, string, string, Task<bool>> confirm, IReadOnlyList<string> projectFolders)
    {
        _projectFolders = projectFolders;
        _runtime = runtime;
        _files = files;
        _clipboard = clipboard;
        _help = help;
        _confirm = confirm;
        _runtime.Changed += OnRuntimeChanged;
        Refresh();
        StartSearchIfNeeded();
    }

    /// <summary>Set up, but no interpreter yet: the list is the next thing the user needs - search right away.</summary>
    private void StartSearchIfNeeded()
    {
        if (_runtime.RisksAcknowledged && !HasInterpreter && !HasSearched)
        {
            _ = FindInterpretersAsync();
        }
    }

    // ---- the notice ----

    public bool RisksAcknowledged => _runtime.RisksAcknowledged;

    public bool NeedsAcknowledgement => !_runtime.RisksAcknowledged;

    /// <summary>The "I have read and understood" box: the confirm button works only when it is ticked.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(AcknowledgeCommand))]
    public partial bool Understood { get; set; }

    /// <summary>Why the stored settings were lost, or null.</summary>
    public string? SettingsProblem => _runtime.SettingsProblem;

    [RelayCommand(CanExecute = nameof(Understood))]
    private void Acknowledge()
    {
        try
        {
            _runtime.AcknowledgeRisks();
            AppLog.Info($"Python nodes: the security notice (version {PythonRuntime.NoticeVersion}) was confirmed");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"The confirmation could not be saved: {ex.Message}";
        }
        Refresh();
        StartSearchIfNeeded();
    }

    [RelayCommand]
    private void OpenSecurityHelp() => _help.ShowPage(HelpPage.PythonSecurityId);

    // ---- the interpreter ----

    /// <summary>A slow step is running: the buttons wait.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsIdle))]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial bool IsBusy { get; set; }

    public bool IsIdle => !IsBusy;

    /// <summary>The result of the last action (an error, or what was done).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasMessage))]
    public partial string? Message { get; set; }

    public bool HasMessage => !string.IsNullOrEmpty(Message);

    public bool HasInterpreter => _runtime.Settings.InterpreterPath is not null;

    public string InterpreterPath => _runtime.Settings.InterpreterPath ?? "No interpreter chosen.";

    /// <summary>"Python 3.13.1 · numpy 2.3.4 · scikit-image 0.25.2" - what is installed there.</summary>
    public string? InterpreterSummary => _runtime.Interpreter is { } python
        ? $"Python {python.Version} · numpy {python.Numpy ?? "NOT installed"} · scikit-image {python.ScikitImage ?? "NOT installed"}"
        : null;

    /// <summary>What stops (or limits) Python nodes with this interpreter, or null.</summary>
    public string? InterpreterProblem => _runtime.InterpreterError
        ?? _runtime.Interpreter?.Problem
        ?? _runtime.Interpreter?.Warning
        ?? (_runtime.Interpreter is { ScikitImage: null }
            ? "scikit-image is not installed: Python nodes run, but code that imports skimage fails."
            : null);

    public bool HasInterpreterProblem => InterpreterProblem is not null;

    /// <summary>The pip command that installs what is missing, or null when nothing is.</summary>
    public string? PipCommand => _runtime.Interpreter is not { } python ? null
        : python.Numpy is null || python.ScikitImage is null ? python.PipInstallCommand
        : python.RepairCommand; // their dependencies (e.g. one installed only for the user)

    public bool HasPipCommand => PipCommand is not null;

    /// <summary>The interpreters found on this computer (described from their files, none of them started).</summary>
    [ObservableProperty]
    public partial IReadOnlyList<PythonCandidate> Candidates { get; set; } = [];

    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(UseSelectedCommand))]
    public partial PythonCandidate? SelectedCandidate { get; set; }

    /// <summary>A search has run (the list, or "nothing found", is shown).</summary>
    [ObservableProperty]
    public partial bool HasSearched { get; set; }

    public bool HasCandidates => Candidates.Count > 0;

    public string CandidatesText => Candidates.Count == 0
        ? "No Python interpreter was found in the usual places. Install Python (python.org), create a venv " +
          "(python -m venv) and install numpy and scikit-image into it - or browse for a python executable."
        : $"Found {Candidates.Count}. Nothing was started to find them: the one you choose is checked by running it. " +
          "A venv with numpy and scikit-image only is the best choice.";

    /// <summary>
    /// Looks for interpreters like an IDE does (installation folders, conda, pyenv, venvs in the usual places and next
    /// to the recent projects, PATH) - reading their files only, see PythonDiscovery.
    /// </summary>
    [RelayCommand]
    private async Task FindInterpretersAsync()
    {
        IsBusy = true;
        Message = "Looking for Python interpreters...";
        try
        {
            Candidates = await Task.Run(() => PythonDiscovery.Find(_projectFolders));
            SelectedCandidate = Candidates.FirstOrDefault(c => c.HasNumpy);
            Message = null;
        }
        finally
        {
            HasSearched = true;
            IsBusy = false;
            OnPropertyChanged(nameof(HasCandidates));
            OnPropertyChanged(nameof(CandidatesText));
        }
    }

    [RelayCommand(CanExecute = nameof(CanUseSelected))]
    private Task UseSelectedAsync() => SelectedCandidate is { } candidate ? UseInterpreterAsync(candidate.Path) : Task.CompletedTask;

    private bool CanUseSelected() => SelectedCandidate is not null;

    [RelayCommand]
    private async Task ChooseInterpreterAsync()
    {
        if (await _files.OpenPythonInterpreterAsync() is { } path)
        {
            await UseInterpreterAsync(path);
        }
    }

    /// <summary>Starts the interpreter once to check it (seconds: it imports numpy) and makes it the one of Python nodes.</summary>
    private async Task UseInterpreterAsync(string path)
    {
        await RunBusyAsync($"Checking {path}...", () =>
        {
            PythonInterpreter python = _runtime.UseInterpreter(path);
            return $"Python {python.Version} is now the interpreter of Python nodes.";
        });
        LogState(_runtime);
    }

    [RelayCommand]
    private Task RecheckAsync() => RunBusyAsync("Examining the interpreter again...", () =>
    {
        _runtime.Recheck();
        return _runtime.InterpreterError is null ? "Examined again." : null;
    });

    [RelayCommand]
    private void ForgetInterpreter()
    {
        try
        {
            _runtime.ForgetInterpreter();
            Message = "No interpreter: Python nodes do not run until one is chosen.";
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"The setting could not be saved: {ex.Message}";
        }
        Refresh();
    }

    [RelayCommand]
    private async Task CopyPipCommandAsync()
    {
        if (PipCommand is { } command)
        {
            await _clipboard.SetTextAsync(command);
            Message = "The command is in the clipboard: run it in a terminal, then press Check again.";
        }
    }

    // ---- installing packages ----

    private string _suggestedPackages = "";
    private readonly Queue<string> _installLines = new();
    private System.Threading.CancellationTokenSource? _installCancel;

    /// <summary>
    /// The packages the Install button installs: what is missing, or whatever the user types (e.g. scikit-learn for a
    /// node's "No module named 'sklearn'").
    /// </summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand))]
    public partial string PackagesToInstall { get; set; } = "";

    /// <summary>pip is running: its output is shown, Cancel stops it.</summary>
    [ObservableProperty]
    [NotifyCanExecuteChangedFor(nameof(InstallCommand), nameof(CancelInstallCommand))]
    public partial bool IsInstalling { get; set; }

    /// <summary>What pip printed (its last lines).</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasInstallOutput), nameof(InstallOutputLastLine))]
    public partial string InstallOutput { get; set; } = "";

    public bool HasInstallOutput => InstallOutput.Length > 0;

    /// <summary>
    /// Where the last line starts: the box's caret goes there, so the newest line is in sight - from its beginning.
    /// (The END of the text would scroll a long last line - a path - to its right end.)
    /// </summary>
    public int InstallOutputLastLine => InstallOutput.LastIndexOf('\n') + 1;

    /// <summary>
    /// Install with --upgrade: installed packages are replaced by their newest version too (the fix for a package that
    /// does not fit the installed NumPy); without it pip keeps what is installed.
    /// </summary>
    [ObservableProperty]
    public partial bool UpgradePackages { get; set; }

    /// <summary>The ready-made sets (Python nodes, model training, extras) with what is installed of each.</summary>
    public IReadOnlyList<PackageSetViewModel> PackageSets { get; } =
        PythonPackageSets.All.Select(set => new PackageSetViewModel(set)).ToList();

    private System.Threading.CancellationTokenSource? _setsCheck;

    /// <summary>Reads which packages of the sets the interpreter has (metadata only - no package's code runs).</summary>
    private async Task RefreshPackageSetsAsync()
    {
        _setsCheck?.Cancel();
        if (_runtime.Interpreter is not { } python)
        {
            foreach (PackageSetViewModel set in PackageSets)
            {
                set.Status = "";
            }
            return;
        }
        var check = _setsCheck = new System.Threading.CancellationTokenSource();
        foreach (PackageSetViewModel set in PackageSets)
        {
            set.Status = "Checking...";
        }
        try
        {
            List<string> all = PackageSets.SelectMany(s => s.Set.Packages).Distinct().ToList();
            IReadOnlyDictionary<string, string?> versions =
                await Task.Run(() => PythonPackageSets.VersionsAsync(python, all, check.Token), check.Token);
            foreach (PackageSetViewModel set in PackageSets)
            {
                set.Show(versions);
            }
        }
        catch (OperationCanceledException)
        {
            // A newer check replaced this one.
        }
        catch (InvalidOperationException ex)
        {
            foreach (PackageSetViewModel set in PackageSets)
            {
                set.Status = ex.Message;
            }
        }
    }

    /// <summary>
    /// The ticked sets into the Install box, then Install - with the same confirmation of the exact pip command. A set
    /// that is complete is installed again only with "Update" (otherwise pip has nothing to do for it).
    /// </summary>
    [RelayCommand]
    private async Task InstallSetsAsync()
    {
        List<string> packages = PackageSets.Where(s => s.IsSelected && (UpgradePackages || !s.IsComplete))
            .SelectMany(s => s.Set.Packages).Distinct().ToList();
        if (packages.Count == 0)
        {
            Message = PackageSets.Any(s => s.IsSelected)
                ? "The ticked sets are installed already. Tick Update to get their newest versions."
                : "Tick the sets to install first.";
            return;
        }
        PackagesToInstall = string.Join(" ", packages);
        if (InstallCommand.CanExecute(null))
        {
            await InstallCommand.ExecuteAsync(null);
        }
    }

    /// <summary>
    /// pip may install here: an interpreter is chosen and the system does not manage it (PEP 668 - then pip refuses,
    /// and the section shows the venv command instead).
    /// </summary>
    public bool CanInstallPackages => _runtime.Interpreter is { ExternallyManaged: false };

    private bool CanInstall() => CanInstallPackages && !IsInstalling && !IsBusy && PackagesToInstall.Trim().Length > 0;

    /// <summary>
    /// Installs the packages with pip into the interpreter - after the user confirmed the exact command - then examines
    /// the interpreter again (and the next computation of a Python node starts a fresh Python, which sees them).
    /// </summary>
    [RelayCommand(CanExecute = nameof(CanInstall))]
    private async Task InstallAsync()
    {
        if (_runtime.Interpreter is not { } python)
        {
            return;
        }
        IReadOnlyList<string> packages;
        try
        {
            packages = PythonPackages.Parse(PackagesToInstall);
        }
        catch (FormatException ex)
        {
            Message = ex.Message;
            return;
        }
        // A package that exists only for the user (pip install --user) must be installed again INTO the interpreter.
        // (numpy's and scikit-image's dependencies are known from the examination; any other package is looked up in
        // the user's folder - e.g. pandas' python-dateutil, which pip would otherwise call "already satisfied".)
        bool ignoreInstalled = packages.Any(p => python.OnlyForTheUser.Contains(p, StringComparer.OrdinalIgnoreCase)
                                                 || python.IsOnlyForTheUser(module: null, p));
        bool upgrade = UpgradePackages;
        string command = PythonPackages.Command(python, packages, ignoreInstalled, upgrade);
        bool agreed = await _confirm(upgrade ? "Install or update Python packages" : "Install Python packages",
            $"pip will download {string.Join(", ", packages)} from the internet (PyPI) and install {(packages.Count == 1 ? "it" : "them")} " +
            (upgrade ? "(an installed package is replaced by its newest version) " : "") +
            $"into this interpreter:{Environment.NewLine}{python.Path}{Environment.NewLine}{Environment.NewLine}" +
            "It runs OUTSIDE the sandbox of Python nodes - exactly as if you typed this command in a terminal - and installing " +
            "a package may run that package's own code. Install only packages you know." +
            $"{Environment.NewLine}{Environment.NewLine}{command}",
            "Install");
        if (!agreed)
        {
            return;
        }

        AppLog.Info($"Python nodes: pip install {string.Join(" ", packages)} into {python.Path}");
        _installLines.Clear();
        InstallOutput = "";
        IsInstalling = true;
        IsBusy = true;
        Message = $"Installing {string.Join(", ", packages)}...";
        _installCancel = new System.Threading.CancellationTokenSource();
        // Progress<T> is created here, on the UI thread: pip's lines arrive on other threads and are posted back here.
        var output = new Progress<string>(AddInstallLine);
        try
        {
            int exit = await PythonPackages.InstallAsync(python, packages, ignoreInstalled, output, _installCancel.Token, upgrade);
            Message = exit == 0
                ? "Installed. The interpreter is examined again; the next computation of a Python node uses a fresh Python."
                : $"pip did not install it (exit code {exit}) - its output is below.";
            AppLog.Info($"Python nodes: pip finished with exit code {exit}");
            if (exit == 0)
            {
                IsBusy = false;
                await RecheckAsync();
            }
        }
        catch (OperationCanceledException)
        {
            Message = "Cancelled: pip was stopped. A package may be half-installed - install it again to be sure.";
        }
        catch (InvalidOperationException ex)
        {
            Message = ex.Message;
        }
        finally
        {
            _installCancel.Dispose();
            _installCancel = null;
            IsInstalling = false;
            IsBusy = false;
            Refresh();
        }
    }

    [RelayCommand(CanExecute = nameof(IsInstalling))]
    private void CancelInstall() => _installCancel?.Cancel();

    private void AddInstallLine(string line)
    {
        _installLines.Enqueue(line);
        while (_installLines.Count > PythonPackages.MaxOutputLines)
        {
            _installLines.Dequeue();
        }
        InstallOutput = string.Join(Environment.NewLine, _installLines);
    }

    /// <summary>
    /// A node's "Install..." (its code imports something this interpreter lacks): the packages go into the Install box.
    /// Nothing is installed here - the user presses Install and confirms the exact pip command, as always.
    /// </summary>
    public void OfferPackages(string packages)
    {
        PackagesToInstall = packages;
        Message = CanInstallPackages
            ? $"A Python node's code needs {packages}. Press Install below - you see the exact pip command first."
            : $"A Python node's code needs {packages}. pip cannot install into this interpreter - see the advice below.";
    }

    /// <summary>What is missing, as the box's text - unless the user typed something else there.</summary>
    private void SuggestPackages()
    {
        string suggestion = _runtime.Interpreter is not { } python ? ""
            : python.Numpy is null || python.ScikitImage is null ? "numpy scikit-image"
            : string.Join(" ", python.MissingDependencies);
        if (PackagesToInstall.Trim().Length == 0 || PackagesToInstall == _suggestedPackages)
        {
            PackagesToInstall = suggestion;
        }
        _suggestedPackages = suggestion;
    }

    // ---- the system sandbox ----

    // The same sentence as on the nodes' isolation badge (PythonIsolation): one wording in the whole app.
    public string SandboxText => _sandbox is { } sandbox ? PythonIsolation.Describe(sandbox.Kind) : "Chosen together with the interpreter.";

    /// <summary>Why the isolation is weaker than possible, or null.</summary>
    public string? SandboxWarning => _sandbox?.Warning;

    public bool HasSandboxWarning => SandboxWarning is not null;

    /// <summary>The AppContainer section: Windows only, and only with an interpreter.</summary>
    public bool ShowsAppContainer => OperatingSystem.IsWindows() && _runtime.Interpreter is not null;

    public bool AppContainerAllowed => _sandbox?.Kind == PythonSandboxKind.AppContainer;

    public bool AppContainerNotAllowed => ShowsAppContainer && !AppContainerAllowed;

    /// <summary>The folders that get (or have) the sandbox's read-only permission.</summary>
    public IReadOnlyList<string> AppContainerFolders => OperatingSystem.IsWindows() && _runtime.Interpreter is { } python
        ? WindowsAppContainer.FoldersOf(python)
        : [];

    [RelayCommand]
    private async Task AllowAppContainerAsync()
    {
        if (!OperatingSystem.IsWindows())
        {
            return; // the section is shown on Windows only
        }
        string folders = string.Join(Environment.NewLine, AppContainerFolders);
        bool agreed = await _confirm("Allow the AppContainer sandbox",
            "VisionNodes will add ONE permission to these folders: its own sandbox identity " +
            $"({WindowsAppContainer.ProfileName}) may READ them - nothing else, and no other program:" +
            $"{Environment.NewLine}{Environment.NewLine}{folders}{Environment.NewLine}{Environment.NewLine}" +
            "Python nodes then run without network and without access to your files. " +
            "Withdraw removes the permission again. Changing the permissions of many files can take a while.",
            "Allow");
        if (!agreed)
        {
            return;
        }
        await RunBusyAsync("Changing the folder permissions...", () =>
        {
            _runtime.AllowAppContainer();
            AppLog.Info($"Python nodes: AppContainer allowed for {folders.Replace(Environment.NewLine, "; ")}");
            return "Allowed: Python nodes now run in the AppContainer sandbox.";
        });
    }

    [RelayCommand]
    private Task WithdrawAppContainerAsync() => RunBusyAsync("Changing the folder permissions...", () =>
    {
        _runtime.WithdrawAppContainer();
        AppLog.Info("Python nodes: AppContainer withdrawn");
        return "Withdrawn: the permission is removed, Python nodes run at Low Integrity Level.";
    });

    // ---- approved code ----

    public string ApprovalsText => _runtime.Trust.Count switch
    {
        0 => "No Python code is approved.",
        1 => "1 piece of Python code is approved.",
        int n => $"{n} pieces of Python code are approved."
    };

    public bool HasApprovals => _runtime.Trust.Count > 0;

    /// <summary>Why the list of approvals was lost, or null.</summary>
    public string? TrustProblem => _runtime.Trust.LoadProblem;

    [RelayCommand]
    private void ForgetApprovals()
    {
        try
        {
            _runtime.Trust.Clear();
            Message = "Every approval is withdrawn: Python code runs only after it is approved again.";
            AppLog.Info("Python nodes: all approvals of code withdrawn");
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            Message = $"The list could not be saved: {ex.Message}";
        }
        Refresh();
    }

    // ---- helpers ----

    /// <summary>
    /// Runs a slow step on a background thread; its result (or error) becomes the message. Errors expected here: not a
    /// Python, no right to change permissions, a file that cannot be written.
    /// </summary>
    private async Task RunBusyAsync(string busyText, Func<string?> step)
    {
        IsBusy = true;
        Message = busyText;
        try
        {
            Message = await Task.Run(step);
        }
        catch (UnauthorizedAccessException ex)
        {
            Message = $"Windows did not allow it: {ex.Message} A Python installed for all users belongs to the administrator - " +
                      "create a venv in your own folder (python -m venv) and choose its python.exe instead.";
        }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or System.ComponentModel.Win32Exception)
        {
            Message = ex.Message;
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    private void OnRuntimeChanged(object? sender, EventArgs e) =>
        Dispatcher.UIThread.Post(Refresh); // Changed may come from the background thread of a slow step

    /// <summary>Everything shown here derives from the runtime: one "all properties changed" after each change.</summary>
    private void Refresh()
    {
        _sandbox = _runtime.Sandbox;
        SuggestPackages();
        _ = RefreshPackageSetsAsync();
        OnPropertyChanged(string.Empty);
        InstallCommand.NotifyCanExecuteChanged(); // depends on the interpreter and IsBusy, not only on its own properties
    }

    /// <summary>What the log should say about Python nodes: the interpreter and the sandbox (a weaker one as a warning).</summary>
    public static void LogState(PythonRuntime runtime)
    {
        if (runtime.InterpreterError is { } error)
        {
            AppLog.Warning($"Python nodes: {error}");
            return;
        }
        if (runtime.Interpreter is not { } python || runtime.Sandbox is not { } sandbox)
        {
            return;
        }
        AppLog.Info($"Python nodes: {python.Path} (Python {python.Version}, numpy {python.Numpy ?? "missing"}, " +
                    $"scikit-image {python.ScikitImage ?? "missing"}), system sandbox {sandbox.Kind}");
        if (sandbox.Warning is { } warning)
        {
            AppLog.Warning($"Python nodes: {warning}");
        }
        if (python.Warning is { } packages)
        {
            AppLog.Warning($"Python nodes: {packages}");
        }
    }

    public void Dispose()
    {
        _runtime.Changed -= OnRuntimeChanged;
        _setsCheck?.Cancel();
    }
}
