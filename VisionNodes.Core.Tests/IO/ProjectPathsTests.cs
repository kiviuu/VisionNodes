using VisionNodes.Core.IO;

namespace VisionNodes.Core.Tests.IO;

public class ProjectPathsTests
{
    private static readonly string ProjectDirectory =
        Path.Combine(Path.GetTempPath(), "VisionNodesProject");

    [Fact]
    public void ToStoredPath_FileInsideProject_IsRelativeWithForwardSlashes()
    {
        string image = Path.Combine(ProjectDirectory, "images", "cells.png");

        string? stored = ProjectPaths.ToStoredPath(image, ProjectDirectory);

        Assert.Equal("images/cells.png", stored);
    }

    [Fact]
    public void ToStoredPath_EmptyPath_ReturnsNull()
    {
        Assert.Null(ProjectPaths.ToStoredPath("  ", ProjectDirectory));
    }

    [Fact]
    public void StoredPath_RoundTripsToOriginalFullPath()
    {
        string image = Path.Combine(ProjectDirectory, "..", "shared", "cells.png");

        string stored = ProjectPaths.ToStoredPath(image, ProjectDirectory)!;
        string resolved = ProjectPaths.ResolveStoredPath(stored, ProjectDirectory);

        Assert.Equal(Path.GetFullPath(image), resolved);
    }
}
