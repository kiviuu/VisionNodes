namespace VisionNodes.Core.IO;

/// <summary>
/// Runs a file operation again when another program holds the file for a moment - typically an antivirus scanning a
/// file that was JUST written (the next step of a batch run reads it, or a data set run replaces it), or the search
/// indexer. Such a lock lasts milliseconds; failing the image for it would be wrong.
/// </summary>
/// <remarks>
/// <para>
/// Only "the file is in use" is retried - Windows' sharing violation (32) and lock violation (33). A missing file, a
/// missing permission or a full disk fail at once: waiting would not change them. A file held open for longer (an
/// image open in an editor that locks it) still fails, after about 1.5 s, with the system's own message.
/// </para>
/// <para>
/// Blocking waits (Thread.Sleep): the callers are worker threads of the evaluation and of batch runs, never the UI
/// thread, and they do synchronous file work anyway.
/// </para>
/// </remarks>
public static class FileRetry
{
    /// <summary>The pauses between the attempts: 50 + 100 + 200 + 400 + 800 ms, about 1.5 s in all.</summary>
    private static readonly int[] Pauses = [50, 100, 200, 400, 800];

    private const int SharingViolation = 32;
    private const int LockViolation = 33;

    /// <summary>"The process cannot access the file because it is being used by another process" (or a locked region).</summary>
    public static bool IsFileInUse(Exception exception) =>
        exception is IOException and not FileNotFoundException and not DirectoryNotFoundException
        && (exception.HResult & 0xFFFF) is SharingViolation or LockViolation;

    public static T Run<T>(Func<T> operation)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                return operation();
            }
            catch (IOException ex) when (attempt < Pauses.Length && IsFileInUse(ex))
            {
                Thread.Sleep(Pauses[attempt]);
            }
        }
    }

    public static void Run(Action operation) => Run(() =>
    {
        operation();
        return true;
    });
}
