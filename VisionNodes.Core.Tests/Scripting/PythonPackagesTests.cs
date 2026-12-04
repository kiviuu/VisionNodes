using VisionNodes.Core.Scripting;

namespace VisionNodes.Core.Tests.Scripting;

/// <summary>
/// Installing packages from the app: only plain package names ever reach pip - nothing it could read as an option, a
/// file, an address, or (with a shell) a second command. pip itself is not run here: it would need the internet.
/// </summary>
public sealed class PythonPackagesTests
{
    [Fact]
    public void PlainNames_AreRead_FromSpacesAndCommas_OnceEach()
    {
        Assert.Equal(["numpy", "scikit-image", "opencv_python", "zope.interface"],
            PythonPackages.Parse(" numpy, scikit-image  opencv_python\nzope.interface NumPy "));
        Assert.Empty(PythonPackages.Parse("  "));
    }

    [Theory]
    [InlineData("--index-url")]                     // an option of pip
    [InlineData("-r")]
    [InlineData("numpy==1.0")]                      // a version (pip would accept it - but nothing else than a name passes)
    [InlineData("numpy>=2")]
    [InlineData("../evil")]                         // a path
    [InlineData("C:\\x\\pkg.whl")]
    [InlineData("https://example.com/p.tar.gz")]    // an address
    [InlineData("git+https://example.com/repo")]
    [InlineData("numpy&calc")]                      // shell characters (no shell is used - they still do not pass)
    [InlineData("$(whoami)")]
    [InlineData("pkg[extra]")]
    [InlineData("-")]
    [InlineData("x-")]                              // a name ends with a letter or digit
    public void AnythingButAPlainName_IsRefused_WithTheWord(string word)
    {
        var error = Assert.Throws<FormatException>(() => PythonPackages.Parse($"numpy {word}"));
        Assert.Contains($"'{word}'", error.Message);
    }

    [Fact]
    public void PipsArguments_AreFixed_TheNamesComeLast()
    {
        Assert.Equal(["-m", "pip", "install", "--disable-pip-version-check", "numpy", "scikit-image"],
            PythonPackages.Arguments(["numpy", "scikit-image"], ignoreInstalled: false));
        Assert.Equal(["-m", "pip", "install", "--disable-pip-version-check", "--ignore-installed", "packaging"],
            PythonPackages.Arguments(["packaging"], ignoreInstalled: true));
        Assert.Throws<ArgumentException>(() => PythonPackages.Arguments(["--user"], ignoreInstalled: false));
        Assert.Throws<ArgumentException>(() => PythonPackages.Arguments([], ignoreInstalled: false));
    }
}
