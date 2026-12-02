namespace VisionNodes.Core.Export.Python;

/// <summary>What the export should contain.</summary>
public sealed record PythonExportOptions
{
    /// <summary>The "if __name__ == '__main__'" block: run the pipeline on a file or a folder from the command line.</summary>
    public bool IncludeCommandLine { get; init; } = true;
}

public enum PythonNoteKind
{
    /// <summary>The script's result may differ from the app's here (shown highlighted).</summary>
    MayDiffer,

    /// <summary>Something the user should know: an unconnected input, a node left out...</summary>
    Warning,

    /// <summary>Plain information (what the pipeline takes and returns).</summary>
    Info
}

/// <summary>A remark about the generated script, optionally tied to lines of it.</summary>
/// <param name="Lines">1-based, inclusive line ranges of the script this note is about (empty = the whole script).</param>
public sealed record PythonExportNote(PythonNoteKind Kind, string Message, IReadOnlyList<(int First, int Last)> Lines);

/// <summary>The generated script and the remarks about it.</summary>
public sealed record PythonExportResult(string Code, IReadOnlyList<PythonExportNote> Notes)
{
    /// <summary>Lines of <see cref="Code"/> whose result may differ from the app (to highlight).</summary>
    public IEnumerable<(int First, int Last)> MayDifferLines =>
        Notes.Where(n => n.Kind == PythonNoteKind.MayDiffer).SelectMany(n => n.Lines);
}

/// <summary>The library versions the export was written and tested with (also shown in the script and in the help).</summary>
public static class PythonExportVersions
{
    public const string Python = "3.13.5";
    public const string Numpy = "2.5.5";
    public const string OpenCv = "4.14.0 (opencv-contrib-python 4.14.0.94)";

    /// <summary>One line for the script header and the help page.</summary>
    public const string TestedWith = "Python " + Python + ", numpy " + Numpy + ", opencv-contrib-python 4.14.0.94";
}
