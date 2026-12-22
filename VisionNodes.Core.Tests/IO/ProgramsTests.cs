using VisionNodes.Core.IO;

namespace VisionNodes.Core.Tests.IO;

public sealed class ProgramsTests : IDisposable
{
    private readonly string _folder = Directory.CreateTempSubdirectory("visionnodes-programs-").FullName;

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    [Fact]
    public void FindIn_ReturnsTheFullPath_OfTheFirstFolderThatHasIt()
    {
        string file = Path.Combine(_folder, OperatingSystem.IsWindows() ? "tool.exe" : "tool");
        File.WriteAllText(file, "");

        Assert.Equal(file, Programs.FindIn("tool", [Path.Combine(_folder, "missing"), _folder]));
        Assert.Equal(file, Programs.FindIn("tool", [$"\"{_folder}\""])); // Windows allows quotes in PATH
        Assert.Null(Programs.FindIn("other", [_folder]));
    }

    [Fact]
    public void FindIn_SkipsRelativeFolders()
    {
        string file = Path.Combine(_folder, OperatingSystem.IsWindows() ? "tool.exe" : "tool");
        File.WriteAllText(file, "");
        string relative = Path.GetRelativePath(Environment.CurrentDirectory, _folder);

        Assert.True(Path.IsPathFullyQualified(relative) || File.Exists(Path.Combine(relative, Path.GetFileName(file))));
        if (!Path.IsPathFullyQualified(relative)) // another drive: there is no relative path
        {
            Assert.Null(Programs.FindIn("tool", [relative]));
        }
        Assert.Null(Programs.FindIn("tool", ["", "."]));
    }

    [Fact]
    public void NeutralFolder_Exists() => Assert.True(Directory.Exists(Programs.NeutralFolder));
}
