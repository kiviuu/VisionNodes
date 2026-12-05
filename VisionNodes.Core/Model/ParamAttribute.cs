namespace VisionNodes.Core.Model;

/// <summary>Which files a FilePath parameter takes (the file dialog's filter).</summary>
public enum FileKind
{
    Image,
    Video,

    /// <summary>A neural network model (ONNX).</summary>
    OnnxModel
}

/// <summary>How a parameter should be edited and stored.</summary>
public enum ParamKind
{
    /// <summary>Editor chosen from the value type (slider, checkbox, combo box, text box).</summary>
    Default,

    /// <summary>A file path: file picker in the UI, stored relative to the project file.</summary>
    FilePath,

    /// <summary>A folder path: folder picker in the UI, stored relative to the project file.</summary>
    FolderPath,

    /// <summary>A small matrix typed as text, one row per line: a multi-line box with a fixed-width font.</summary>
    Kernel,

    /// <summary>Program code (a Python node's): a large multi-line editor - and code that must be approved before it runs.</summary>
    Code,

    /// <summary>
    /// The values of the variables a node's code declares (a Python node's "sigma: float = 2.0  # 0..10"): stored as
    /// one text, shown as one editor per variable - sliders, check boxes, drop-downs.
    /// </summary>
    CodeVariables,

    /// <summary>
    /// A node's ports, stored as one text ("image: Image, mask: Mask? -> result: Image") and edited as a list: a row
    /// per port with its name, type and (for an input) whether it may stay unconnected.
    /// </summary>
    Ports,

    /// <summary>
    /// A Dataset node's manual corrections of its annotations: stored as one JSON text, shown as a summary with the
    /// button that opens the review window (they are made there, not typed).
    /// </summary>
    AnnotationCorrections
}

/// <summary>
/// Marks a node property as a user-editable parameter.
/// Usage: <c>[Param("Sigma", Min = 0.1, Max = 50)]</c>
/// </summary>
/// <remarks>
/// <para>
/// One attribute drives three things: the UI parameter panel (editor type, label, slider range),
/// project serialization (which properties go into the node state) and contract tests
/// (every parameter must bump <see cref="Node.Version"/> when changed).
/// </para>
/// <para>
/// Supported property types: double, int, bool, string and enums. The property needs a public
/// getter and setter, and the setter must go through <c>SetParameter</c>.
/// </para>
/// <para>
/// <see cref="Min"/>/<see cref="Max"/> are hints for the UI (slider range). Domain rules such as
/// "Sigma must be greater than 0" are still checked by the node in Evaluate.
/// </para>
/// </remarks>
[AttributeUsage(AttributeTargets.Property, AllowMultiple = false, Inherited = true)]
public sealed class ParamAttribute : Attribute
{
    public ParamAttribute(string displayName) => DisplayName = displayName;

    public string DisplayName { get; }

    // Attribute arguments must be compile-time constants (numbers, strings, enums, typeof(...)).
    // double.NegativeInfinity is a const, so "no limit" can be the default.
    public double Min { get; set; } = double.NegativeInfinity;

    public double Max { get; set; } = double.PositiveInfinity;

    /// <summary>
    /// Slider moves on a logarithmic scale: equal slider steps multiply the value by equal factors
    /// (0.1 -> 1 takes as much slider as 1 -> 10). Right for parameters whose useful values span
    /// orders of magnitude, like a blur sigma. Requires a finite range with Min &gt; 0.
    /// </summary>
    public bool Logarithmic { get; set; }

    /// <summary>
    /// The slider and the number box move in steps of this size, counted from Min (Min = 0, Step = 5: 0, 5, 10...);
    /// 0 = no steps (whole numbers for an int, any value for a double). For a linear number with a finite range.
    /// </summary>
    public double Step { get; set; }

    public ParamKind Kind { get; set; } = ParamKind.Default;

    /// <summary>For Kind = FilePath: images (default), videos or models - what the file dialog offers.</summary>
    public FileKind Files { get; set; } = FileKind.Image;

    public string? Description { get; set; }

    /// <summary>
    /// False for a parameter the node's outputs do not depend on - a label, like a Python node's own name. Its setter
    /// then does NOT use SetParameter: a new Version would compute the node again for nothing (for a Python node,
    /// seconds). Rare on purpose: the contract test (NodeRegistryTests) checks that every other parameter does bump it.
    /// </summary>
    public bool AffectsResult { get; set; } = true;
}
