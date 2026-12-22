namespace VisionNodes.Core.Evaluation;

/// <summary>
/// Implemented by nodes that read a file from disk: their result depends on more than parameters and inputs, so the
/// cache also asks whether the file is still the one they read.
/// </summary>
/// <remarks>
/// Asked before every evaluation of the node, on the evaluation's thread, on a snapshot's copy: it must be quick - look
/// at the file's entry, never read it. A contract test checks that every node with a parameter for a file to read
/// implements this.
/// </remarks>
public interface IFileSource
{
    /// <summary>
    /// The file the node would read now, as <see cref="FileStamp.Of"/> describes it; null when it would read none. May
    /// throw like Evaluate does (no such folder); the message then counts as the answer.
    /// </summary>
    string? GetFileStamp();
}

/// <summary>Tells whether a file changed: its path, size and time of the last change, as one text.</summary>
public static class FileStamp
{
    public static string? Of(string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }
        var file = new FileInfo(path);
        return file.Exists ? $"{path}|{file.Length}|{file.LastWriteTimeUtc.Ticks}" : $"{path}|missing";
    }

    /// <summary>The stamp of a node: null for one that reads no file (or is bypassed: it does not run).</summary>
    internal static string? Of(Model.Node node)
    {
        if (node.IsBypassed || node is not IFileSource source)
        {
            return null;
        }
        try
        {
            return source.GetFileStamp();
        }
        catch (Exception ex)
        {
            return ex.Message; // as in Evaluate: any error is the node's own; another one later means another state
        }
    }
}
