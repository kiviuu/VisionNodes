using System.Text.Json;
using System.Text.Json.Nodes;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Serialization;

/// <summary>A file or folder parameter of a project that points to another computer.</summary>
/// <param name="NodeName">The node's type name, for the question to the user ("Load image").</param>
/// <param name="ParameterName">The parameter's display name ("File").</param>
/// <param name="Parameter">The parameter's key in the saved state ("filePath").</param>
/// <param name="Path">The path as the node would use it (resolved against the project's folder).</param>
public sealed record NetworkPathUse(Guid NodeId, string NodeName, string ParameterName, string Parameter, string Path);

/// <summary>
/// Finds - and removes - paths of a project document that lead to another computer (\\server\share\...), BEFORE the
/// document is loaded: loading starts the computation, and the computation opens the files.
/// </summary>
/// <remarks>
/// <para>
/// Why it matters (Windows): opening \\server\share\x.png makes Windows connect to that server over SMB and sign in
/// there AUTOMATICALLY, with the user's account - the server receives a hash of the user's password (NTLM) that can be
/// cracked or relayed. A shared project file is all it takes: open it, and its Load image node "reads an image". The
/// app therefore asks before a project's network paths are used, and offers to open it without them.
/// </para>
/// <para>
/// Not counted: paths on the same server as the project file itself (a project opened from \\server\projects reads
/// its images from \\server\projects\images - the user chose that server by opening the file). Mapped drive letters
/// (Z:) are the user's own mapping. On Linux and macOS a path like //server is an ordinary local path: nothing to find.
/// </para>
/// </remarks>
public static class NetworkPaths
{
    /// <summary>
    /// A path that Windows would open over the network or as a device: \\server\share, //server/share,
    /// \\?\UNC\server\share, \\.\pipe\... - anything starting with two separators, except the extended forms of a LOCAL
    /// drive (\\?\C:\..., \\.\C:\...). The same for \??\, the prefix Windows itself turns \\?\ into: .NET passes it on
    /// unchanged, so \??\UNC\server\share reaches the server although it starts with one backslash only.
    /// </summary>
    public static bool IsNetworkPath(string? path)
    {
        if (path is null)
        {
            return false;
        }
        bool native = path.StartsWith(@"\??\", StringComparison.Ordinal);
        if (!native && (path.Length < 2 || !IsSeparator(path[0]) || !IsSeparator(path[1])))
        {
            return false;
        }
        // \\?\C:\photos, \\.\C:\photos or \??\C:\photos: a local drive in the long-path / device syntax.
        return !(path.Length >= 6 && path[2] is '?' or '.' && IsSeparator(path[3]) && char.IsAsciiLetter(path[4]) && path[5] == ':');
    }

    /// <summary>The server of a network path ("server" for \\server\share\x and \\?\UNC\server\share\x), else null.</summary>
    public static string? HostOf(string? path)
    {
        if (!IsNetworkPath(path))
        {
            return null;
        }
        string[] parts = path!.Split(['\\', '/'], StringSplitOptions.RemoveEmptyEntries);
        if (parts.Length >= 3 && parts[0] is "?" or "." or "??" && string.Equals(parts[1], "UNC", StringComparison.OrdinalIgnoreCase))
        {
            return parts[2];
        }
        return parts.Length >= 1 && parts[0] is not ("?" or "." or "??") ? parts[0] : null;
    }

    /// <summary>
    /// Every file / folder parameter of the document (groups included) that points to another computer - empty
    /// everywhere but on Windows.
    /// </summary>
    /// <param name="projectDirectory">What relative paths are relative to (null: the paths are absolute).</param>
    /// <param name="projectFile">The project file itself: paths on ITS server are not reported (null: none).</param>
    public static IReadOnlyList<NetworkPathUse> Find(GraphDocument document, NodeRegistry registry, string? projectDirectory,
        string? projectFile = null) =>
        OperatingSystem.IsWindows() ? FindAnyOs(document, registry, projectDirectory, projectFile) : [];

    /// <summary>
    /// <see cref="Find"/> on any system - what the document WOULD open on Windows (the tests run on every system).
    /// </summary>
    public static IReadOnlyList<NetworkPathUse> FindAnyOs(GraphDocument document, NodeRegistry registry,
        string? projectDirectory, string? projectFile)
    {
        string? ownHost = HostOf(projectFile);
        var found = new List<NetworkPathUse>();
        Collect(document, registry, projectDirectory, ownHost, found);
        return found;
    }

    private static void Collect(GraphDocument document, NodeRegistry registry, string? projectDirectory, string? ownHost,
        List<NetworkPathUse> found)
    {
        foreach (NodeDocument node in document.Nodes)
        {
            if (node.Group is { } group)
            {
                Collect(group.Graph, registry, projectDirectory, ownHost, found);
            }
            // An unknown type or a broken state: the loader reports it right after; nothing to look at here.
            if (registry.Find(node.TypeId) is not { } descriptor || node.State.ValueKind != JsonValueKind.Object)
            {
                continue;
            }
            foreach (JsonProperty property in node.State.EnumerateObject())
            {
                if (descriptor.FindParameter(property.Name) is not { Kind: ParamKind.FilePath or ParamKind.FolderPath } parameter
                    || property.Value.ValueKind != JsonValueKind.String
                    || property.Value.GetString() is not { Length: > 0 } stored)
                {
                    continue;
                }
                string path = Resolve(stored, projectDirectory);
                if (IsNetworkPath(path) && !(ownHost is not null && string.Equals(HostOf(path), ownHost, StringComparison.OrdinalIgnoreCase)))
                {
                    found.Add(new NetworkPathUse(node.Id, descriptor.DisplayName, parameter.DisplayName, property.Name, path));
                }
            }
        }
    }

    /// <summary>As the loader resolves it (relative to the project's folder); the text itself if it is no valid path.</summary>
    private static string Resolve(string stored, string? projectDirectory)
    {
        try
        {
            return projectDirectory is null ? stored : ProjectPaths.ResolveStoredPath(stored, projectDirectory);
        }
        catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
        {
            return stored;
        }
    }

    /// <summary>
    /// The document with these parameters emptied (as if no file were chosen): the nodes stay, show "no file", and the
    /// user can choose a local one. The original is not changed.
    /// </summary>
    public static GraphDocument Without(GraphDocument document, IReadOnlyCollection<NetworkPathUse> uses)
    {
        // Through JSON rather than copying every property by hand: a field added to the document later is kept too.
        JsonNode root = JsonSerializer.SerializeToNode(document, GraphJsonOptions.Instance)!;
        ILookup<Guid, string> byNode = uses.ToLookup(u => u.NodeId, u => u.Parameter);
        Clear(root, byNode);
        return root.Deserialize<GraphDocument>(GraphJsonOptions.Instance)!;
    }

    private static void Clear(JsonNode graph, ILookup<Guid, string> byNode)
    {
        foreach (JsonNode? node in graph["nodes"]?.AsArray() ?? [])
        {
            if (node is null)
            {
                continue;
            }
            if (node["group"]?["graph"] is { } inner)
            {
                Clear(inner, byNode);
            }
            if (node["id"]?.GetValue<Guid>() is { } id && byNode.Contains(id) && node["state"] is JsonObject state)
            {
                foreach (string parameter in byNode[id])
                {
                    state[parameter] = null;
                }
            }
        }
    }

    private static bool IsSeparator(char c) => c is '\\' or '/';
}
