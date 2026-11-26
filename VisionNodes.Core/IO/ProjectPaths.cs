namespace VisionNodes.Core.IO;

/// <summary>
/// Converts file paths stored inside project files (images, source/output folders).
/// Ported from SmartExchanger (NodeStateSerializer.ConvertTexturePathForSave / ResolveTexturePath).
/// </summary>
/// <remarks>
/// Paths are stored relative to the project file when possible, so a project folder
/// with its images can be moved or copied to another machine and still work.
/// </remarks>
public static class ProjectPaths
{
    /// <summary>
    /// Returns the form of <paramref name="path"/> that should be written to the project file:
    /// relative to <paramref name="projectDirectory"/> if both are on the same root,
    /// otherwise the full path.
    /// </summary>
    public static string? ToStoredPath(string? path, string projectDirectory)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        string fullPath = Path.GetFullPath(path);
        string fullProjectDirectory = Path.GetFullPath(projectDirectory);

        // Different drives on Windows (C:\ vs D:\): a relative path is impossible.
        if (!string.Equals(Path.GetPathRoot(fullPath), Path.GetPathRoot(fullProjectDirectory),
                StringComparison.OrdinalIgnoreCase))
        {
            return fullPath;
        }

        return Path.GetRelativePath(fullProjectDirectory, fullPath).Replace('\\', '/');
    }

    /// <summary>Turns a path read from the project file back into a full path.</summary>
    public static string ResolveStoredPath(string storedPath, string projectDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(storedPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        return Path.IsPathRooted(storedPath)
            ? Path.GetFullPath(storedPath)
            : Path.GetFullPath(Path.Combine(projectDirectory, storedPath));
    }
}
