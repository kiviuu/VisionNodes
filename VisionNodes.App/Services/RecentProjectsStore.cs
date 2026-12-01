using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace VisionNodes.App.Services;

/// <summary>Remembers the recently used project files between sessions.</summary>
public interface IRecentProjectsStore
{
    IReadOnlyList<string> Load();

    void Save(IReadOnlyList<string> paths);
}

/// <summary>
/// Stores the list as JSON in the user's settings folder:
/// Windows %APPDATA%\VisionNodes, Linux ~/.config/VisionNodes, macOS ~/Library/Application Support/VisionNodes.
/// </summary>
/// <remarks>
/// A convenience, nothing more: a missing, unreadable or broken file simply means "no recent projects",
/// and a failed save is ignored. It must never stop the user from working.
/// </remarks>
public sealed class RecentProjectsStore : IRecentProjectsStore
{
    // SpecialFolder.ApplicationData maps to the right per-user folder on every platform.
    private static readonly string Folder =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "VisionNodes");

    private static readonly string FilePath = Path.Combine(Folder, "recent-projects.json");

    public IReadOnlyList<string> Load()
    {
        try
        {
            return File.Exists(FilePath)
                ? JsonSerializer.Deserialize<List<string>>(File.ReadAllText(FilePath)) ?? []
                : [];
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
        {
            return [];
        }
    }

    public void Save(IReadOnlyList<string> paths)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            File.WriteAllText(FilePath, JsonSerializer.Serialize(paths));
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            // See remarks: losing the list is acceptable, interrupting the user is not.
        }
    }
}
