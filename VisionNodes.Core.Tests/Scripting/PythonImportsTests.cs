using VisionNodes.Core.Scripting;
using VisionNodes.Core.Tests.Export;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>What a node's code imports, read without running it - and asked of the interpreter.</summary>
public sealed class PythonImportsTests : IDisposable
{
    private readonly string _folder = Path.Combine(Path.GetTempPath(), "visionnodes-python-imports", Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        if (Directory.Exists(_folder))
        {
            Directory.Delete(_folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("import numpy as np", "numpy")]
    [InlineData("import skimage.filters", "skimage")]
    [InlineData("import os, skimage.morphology as morph, scipy", "os skimage scipy")]
    [InlineData("from skimage.segmentation import watershed, slic", "skimage")]
    [InlineData("from sklearn import (\n    cluster,\n    metrics)", "sklearn")]
    [InlineData("def process(image):\n    import cv2\n    return image", "cv2")] // inside a function too
    [InlineData("import numpy as np  # numpy, not import pandas", "numpy")] // a comment is not code
    [InlineData("import numpy; import PIL.Image", "numpy PIL")]
    [InlineData("import numpy\nimport numpy as np\nfrom numpy import pi", "numpy")] // each once
    public void Imports_GiveTheTopLevelModules(string code, string expected) =>
        Assert.Equal(expected.Split(' '), PythonImports.Modules(code));

    [Theory]
    [InlineData("from . import helpers")] // the code's own package: nothing to install
    [InlineData("from .helpers import x")]
    [InlineData("# import pandas")]
    [InlineData("text = 'import pandas'")]
    [InlineData("importance = 3")]
    [InlineData("\"\"\"Docstring.\n\nimport pandas - mentioned in the text only.\n\"\"\"\nx = 1")]
    [InlineData("x = '''\nfrom pandas import DataFrame\n'''")]
    [InlineData("")]
    public void TextThatIsNotAnImport_GivesNothing(string code) => Assert.Empty(PythonImports.Modules(code));

    [Fact]
    public void AfterADocstring_ImportsCountAgain() =>
        Assert.Equal(["scipy"], PythonImports.Modules("\"\"\"Uses scipy.\n\"\"\"\nimport scipy\n"));

    [Theory]
    [InlineData("skimage", "scikit-image")]
    [InlineData("sklearn", "scikit-learn")]
    [InlineData("PIL", "pillow")]
    [InlineData("dateutil", "python-dateutil")] // pandas needs it
    [InlineData("scipy", "scipy")] // the usual case: the same name
    public void Modules_MapToTheirPipPackage(string module, string package) =>
        Assert.Equal(package, PythonImports.PackageOf(module));

    [Theory]
    [InlineData("ModuleNotFoundError: No module named 'skimage'", "skimage")]
    [InlineData("No module named 'skimage.filters'", "skimage")]
    // pandas' own error: the code imports pandas, the missing one is its dependency - reading the code cannot see it.
    [InlineData("ImportError: Unable to import required dependencies:\ndateutil: No module named 'dateutil'", "dateutil")]
    [InlineData("ValueError: something else", null)]
    [InlineData(null, null)]
    public void AnError_TellsWhichModuleIsMissing(string? error, string? module) =>
        Assert.Equal(module, PythonImports.MissingModuleIn(error));

    [Theory]
    [InlineData("ModuleNotFoundError: No module named 'skimage'", true, false)]
    [InlineData("ImportError: Unable to import required dependencies:\ndateutil: No module named 'dateutil'", true, false)]
    // The symptom in a worker that saw such a failure before - after which it must not be used again.
    [InlineData("AttributeError: partially initialized module 'pandas' has no attribute '_pandas_datetime_CAPI' (most likely due to a circular import)", true, true)]
    [InlineData("NameError: name 'imagee' is not defined", false, false)]
    [InlineData("ValueError: ImportError mentioned later", false, false)]
    public void ImportFailures_AreRecognised(string error, bool importFailure, bool halfImported)
    {
        Assert.Equal(importFailure, PythonImports.IsImportFailure(error));
        Assert.Equal(halfImported, PythonImports.IsHalfImported(error));
    }

    [Theory]
    [InlineData("SecurityBlocked: VisionNodes: 'winreg.SetValue' (changing the registry) is not allowed in a Python node.", true)]
    [InlineData("ModuleNotFoundError: No module named 'x'", true)]
    [InlineData("NameError: name 'imagee' is not defined", false)]
    public void TheWorker_IsNotReused_AfterAFailedImportOrARefusal(string error, bool spoils) =>
        Assert.Equal(spoils, PythonImports.SpoilsTheWorker(error));

    [Fact]
    public void APackageInTheUsersOwnFolder_IsRecognised_ByItsModuleOrItsDistInfo()
    {
        // The layout pip --user leaves: the module's folder and "<name>-<version>.dist-info" ('-' written as '_').
        string userSite = Path.Combine(_folder, "user-site");
        Directory.CreateDirectory(Path.Combine(userSite, "dateutil"));
        Directory.CreateDirectory(Path.Combine(userSite, "python_dateutil-2.9.0.post0.dist-info"));
        var interpreter = new PythonInterpreter("python", "python", [], "3.12.3", "2.3.5", null) { UserSitePackages = userSite };

        Assert.True(interpreter.IsOnlyForTheUser("dateutil", "python-dateutil"));
        Assert.True(interpreter.IsOnlyForTheUser(module: null, "Python-Dateutil")); // by the package name alone (pip's rules)
        Assert.False(interpreter.IsOnlyForTheUser("pandas", "pandas"));
        Assert.Contains("--ignore-installed python-dateutil",
            interpreter.ExplainMissingModule("dateutil: No module named 'dateutil'"));
    }

    [PythonNodeFact]
    public void TheInterpreter_NamesOnlyTheModulesItDoesNotHave()
    {
        PythonInterpreter interpreter = PythonInterpreter.Probe(PythonEnvironment.NodeExecutable!);

        IReadOnlyList<string> missing = interpreter.FindMissingModules(["json", "numpy", "visionnodes_surely_missing_module", "not a name"]);

        Assert.Equal(["visionnodes_surely_missing_module"], missing); // the standard library and numpy are there
    }

    [PythonNodeFact]
    public async Task TheRuntime_AnswersForItsInterpreter_AndRemembersTheAnswer()
    {
        using var runtime = new PythonRuntime(_folder);
        Assert.Empty(await runtime.FindMissingModulesAsync(["visionnodes_surely_missing_module"])); // no interpreter: nothing known

        runtime.UseInterpreter(PythonEnvironment.NodeExecutable!);
        IReadOnlyList<string> first = await runtime.FindMissingModulesAsync(["numpy", "visionnodes_surely_missing_module"]);
        IReadOnlyList<string> again = await runtime.FindMissingModulesAsync(["visionnodes_surely_missing_module", "numpy"]);

        Assert.Equal(["visionnodes_surely_missing_module"], first);
        Assert.Equal(["visionnodes_surely_missing_module"], again);
    }
}
