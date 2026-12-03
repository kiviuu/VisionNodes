using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// Finding interpreters without running them: environments are built here as plain files (an empty "python", a
/// pyvenv.cfg, the packages' metadata folders) - exactly what the search reads.
/// </summary>
public sealed class PythonDiscoveryTests : IDisposable
{
    private readonly string _root = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "discovery-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_root))
        {
            Directory.Delete(_root, recursive: true);
        }
    }

    /// <summary>A fake environment in the layout of this system; returns its python's path.</summary>
    private string Environment(string folder, string? pyvenvConfig, params string[] packages)
    {
        string root = Path.Combine(_root, folder);
        string bin = OperatingSystem.IsWindows() ? (pyvenvConfig is null ? root : Path.Combine(root, "Scripts")) : Path.Combine(root, "bin");
        Directory.CreateDirectory(bin);
        string python = Path.Combine(bin, OperatingSystem.IsWindows() ? "python.exe" : "python3");
        File.WriteAllText(python, "");
        if (pyvenvConfig is not null)
        {
            File.WriteAllText(Path.Combine(root, "pyvenv.cfg"), pyvenvConfig);
        }
        else if (OperatingSystem.IsWindows())
        {
            File.WriteAllText(Path.Combine(root, "python313.dll"), "");
        }
        string site = OperatingSystem.IsWindows() ? Path.Combine(root, "Lib", "site-packages") : Path.Combine(root, "lib", "python3.13", "site-packages");
        Directory.CreateDirectory(site);
        foreach (string package in packages)
        {
            Directory.CreateDirectory(Path.Combine(site, package + ".dist-info"));
        }
        return python;
    }

    private const string Venv = "home = /somewhere\nversion_info = 3.13.1.final.0\ninclude-system-site-packages = false\n";

    [Fact]
    public void AVenvNextToAProject_IsFound_WithItsVersionAndPackages()
    {
        string python = Environment(Path.Combine("project", ".venv"), Venv, "numpy-2.3.4", "scikit_image-0.25.2", "pillow-11.0.0");

        PythonCandidate found = Assert.Single(PythonDiscovery.Find([Path.Combine(_root, "project")], standardLocations: false));

        Assert.Equal(Path.GetFullPath(python), found.Path);
        Assert.Equal(PythonOrigin.VirtualEnvironment, found.Origin);
        Assert.Equal("3.13.1", found.Version);
        Assert.Equal("2.3.4", found.Numpy);
        Assert.Equal("0.25.2", found.ScikitImage);
        Assert.Equal("venv · Python 3.13.1 · numpy 2.3.4 · scikit-image 0.25.2", found.Description);
    }

    [Fact]
    public void TheMostUsefulComeFirst()
    {
        Environment(Path.Combine("a", ".venv"), Venv);                                       // nothing installed
        Environment(Path.Combine("b", ".venv"), Venv, "numpy-2.3.4");                        // numpy only
        Environment(Path.Combine("c", ".venv"), Venv, "numpy-2.3.4", "scikit_image-0.25.2"); // ready for scikit-image

        IReadOnlyList<PythonCandidate> found = PythonDiscovery.Find(
            new[] { "a", "b", "c" }.Select(p => Path.Combine(_root, p)), standardLocations: false);

        Assert.Equal(["c", "b", "a"], found.Select(c => Path.GetFileName(Path.GetDirectoryName(c.Environment))));
    }

    [Fact]
    public void AVenvSharingTheSystemPackages_CountsThem()
    {
        string basePython = Environment("base", pyvenvConfig: null, "numpy-1.26.4");
        string home = Path.GetDirectoryName(basePython)!;
        Environment(Path.Combine("project", ".venv"), $"home = {home}\nversion = 3.13.0\ninclude-system-site-packages = true\n");

        PythonCandidate found = Assert.Single(PythonDiscovery.Find([Path.Combine(_root, "project")], standardLocations: false));

        Assert.Equal("1.26.4", found.Numpy);
        Assert.Equal("3.13.0", found.Version);
    }

    [Fact]
    public void AnInstallation_IsRecognisedByItsFiles()
    {
        Environment("Python313", pyvenvConfig: null, "numpy-2.3.4");

        PythonCandidate found = Assert.Single(PythonDiscovery.Find([Path.Combine(_root, "Python313")], standardLocations: false));

        Assert.Equal(PythonOrigin.Installation, found.Origin);
        Assert.Equal("3.13", found.Version);
    }

    [Fact]
    public void AProgramCalledPython_ThatIsNoInterpreter_IsLeftOut()
    {
        string folder = Path.Combine(_root, "tool");
        Directory.CreateDirectory(Path.Combine(folder, OperatingSystem.IsWindows() ? "" : "bin"));
        File.WriteAllText(Path.Combine(folder, OperatingSystem.IsWindows() ? "python.exe" : Path.Combine("bin", "python3")), "");

        Assert.Empty(PythonDiscovery.Find([folder], standardLocations: false));
    }

    [Fact]
    public void TheStandardSearch_RunsWithoutErrors()
    {
        // What it finds depends on the computer; it must just not fail on folders it may not read.
        IReadOnlyList<PythonCandidate> found = PythonDiscovery.Find();

        Assert.All(found, c => Assert.True(File.Exists(c.Path)));
    }

    [PythonNodeFact]
    public void WhatTheFilesSay_MatchesWhatPythonSays()
    {
        PythonCandidate? found = PythonDiscovery.Inspect(PythonEnvironment.NodeExecutable!);
        PythonInterpreter probed = PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!);

        Assert.NotNull(found);
        Assert.StartsWith(found.Version!, probed.Version);
        Assert.Equal(probed.Numpy, found.Numpy);
        Assert.Equal(probed.ScikitImage, found.ScikitImage);
    }
}

/// <summary>
/// What the user is told when a package is missing - above all the surprise of a package installed only for the user
/// (pip install --user), which Python nodes do not see because they run Python isolated.
/// </summary>
public sealed class PythonMissingPackageTests : IDisposable
{
    private readonly string _userSite = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "user-site-" + Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_userSite))
        {
            Directory.Delete(_userSite, recursive: true);
        }
    }

    private PythonInterpreter Interpreter(IReadOnlyList<string>? missing = null, IReadOnlyList<string>? forUser = null) =>
        new("/py/python3", "/py/python3", [], "3.12.3", "2.3.5", "0.26.0")
        {
            UserSitePackages = _userSite, MissingDependencies = missing ?? [], OnlyForTheUser = forUser ?? []
        };

    [Fact]
    public void APackageOnlyForTheUser_IsExplained_WithTheCommandThatFixesIt()
    {
        Directory.CreateDirectory(Path.Combine(_userSite, "packaging"));

        string? text = Interpreter().ExplainMissingModule("ModuleNotFoundError: No module named 'packaging'");

        Assert.NotNull(text);
        Assert.Contains("installed only for your user", text);
        Assert.Contains("-m pip install --ignore-installed packaging", text);
    }

    [Fact]
    public void AMissingPackage_GetsItsPipName()
    {
        string? text = Interpreter().ExplainMissingModule("ModuleNotFoundError: No module named 'skimage.filters'");

        Assert.NotNull(text);
        Assert.Contains("is not installed in the interpreter", text);
        Assert.Contains("-m pip install scikit-image", text);
    }

    [Fact]
    public void OtherErrors_AreLeftAsTheyAre()
    {
        Assert.Null(Interpreter().ExplainMissingModule("NameError: name 'x' is not defined"));
    }

    [Fact]
    public void MissingDependencies_AreAWarning_WithTheRepairCommand()
    {
        PythonInterpreter python = Interpreter(missing: ["packaging"], forUser: ["packaging"]);

        Assert.Null(python.Problem); // numpy works: Python nodes run, code using scikit-image fails
        Assert.Contains("packaging is installed only for your user", python.Warning);
        Assert.EndsWith("-m pip install --ignore-installed packaging", python.RepairCommand);
        Assert.Null(Interpreter().Warning);
    }

    [Fact]
    public void Commands_AreInTheSyntaxOfThisSystemsTerminal()
    {
        PythonInterpreter python = Interpreter(missing: ["packaging"]);

        if (OperatingSystem.IsWindows())
        {
            // PowerShell: a quoted program needs the call operator.
            Assert.Equal("& \"/py/python3\" -m pip install --ignore-installed packaging", python.RepairCommand);
            Assert.Contains(@"$env:USERPROFILE\venvs\visionnodes\Scripts\python.exe", python.VenvCommand);
        }
        else
        {
            // bash / zsh: no call operator, ~ unquoted (so the shell expands it), bin/ instead of Scripts\.
            Assert.Equal("\"/py/python3\" -m pip install --ignore-installed packaging", python.RepairCommand);
            Assert.Equal("\"/py/python3\" -m venv ~/venvs/visionnodes && ~/venvs/visionnodes/bin/python -m pip install numpy scikit-image",
                python.VenvCommand);
        }
    }

    [Fact]
    public void APythonManagedByTheSystem_GetsTheVenvCommand_NotPip()
    {
        // Ubuntu's or Homebrew's Python (PEP 668): pip refuses to install there, a venv is the way.
        PythonInterpreter python = Interpreter(missing: ["packaging"]) with { ExternallyManaged = true };

        Assert.Equal(python.VenvCommand, python.RepairCommand);
        Assert.Contains("managed by the system", python.Warning);
        Assert.Contains(python.VenvCommand, python.ExplainMissingModule("ModuleNotFoundError: No module named 'packaging'"));
        Assert.DoesNotContain("--ignore-installed", python.Warning);
    }

    [PythonNodeFact]
    public void AHealthyEnvironment_MissesNothing()
    {
        PythonInterpreter probed = PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!);

        Assert.Empty(probed.MissingDependencies);
        Assert.NotEqual("", probed.UserSitePackages);
    }
}
