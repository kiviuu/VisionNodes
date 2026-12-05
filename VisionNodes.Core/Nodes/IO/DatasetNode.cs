using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.IO;

/// <summary>The annotation format of a data set.</summary>
public enum DatasetFormat
{
    [Description("Ultralytics YOLO: one .txt per image (class and normalized box or polygon) plus data.yaml.")]
    Yolo,

    [Description("COCO: one JSON file per split (instances_train.json, instances_val.json) with boxes and polygons.")]
    Coco,

    [Description("Image classification (Ultralytics): train/<class>/ and val/<class>/ folders, one class per image - the " +
                 "class with the most object pixels, or the background class for an image without objects.")]
    Classification
}

/// <summary>What is written for every object.</summary>
public enum AnnotationShape
{
    [Description("Bounding boxes: for object detection.")]
    Boxes,

    [Description("Outlines (polygons): for instance segmentation. COCO also gets the box of every object.")]
    Polygons
}

/// <summary>
/// Turns the pipeline into a training data set: a batch run saves the image of every item into images/train or
/// images/val and the objects (one label map per class) as YOLO or COCO annotations.
/// </summary>
/// <remarks>
/// <para>
/// Like <see cref="OutputNode"/> it is a sink: the editor only counts the objects (and checks that the label map
/// fits the image); writing happens in a batch run only. The batch runner reads both inputs from the evaluation
/// cache - the same way it reads the Output node's image - so nothing is copied for the node.
/// </para>
/// <para>
/// The objects come as LABELS, not as a mask (like Object features): one label = one annotated object, so what
/// "Filter objects" or watershed decided is exactly what ends up in the data set. A mask goes through
/// Connected components first.
/// </para>
/// <para>
/// The split into train / val is planned BEFORE the run (BatchPlan), from the seed: the same settings give the
/// same split every time, whatever order the parallel workers finish in.
/// </para>
/// <para>
/// CLASSES: the "Classes" parameter (fire, smoke) gives the node one Objects input per class, named after it - the
/// ports follow the parameter, like a reroute point's follow its kind. Class inputs are OPTIONAL: a class nobody
/// detects in this pipeline is simply not annotated, the rest of the data set is still written. The class number in
/// the files is the position in the list, so new classes go at the END (earlier runs keep their numbers).
/// </para>
/// <para>
/// The Preview output draws exactly what the files will get: boxes or outlines and class names.
/// </para>
/// <para>
/// Augmentation ("Aug:" parameters) happens while WRITING, not as a node of the graph: the graph computes one
/// result per item, while augmentation turns one training image into several. See <see cref="Augmentation"/>.
/// </para>
/// </remarks>
[Node("io.dataset", "Dataset", Category = "Input/Output",
    Description = "A batch run writes a training data set: the images plus YOLO or COCO annotations of the objects, split into train and val.")]
public sealed class DatasetNode : Node
{
    public const string ImagePort = "image";
    public const string ObjectsPort = "objects";
    public const string CountPort = "count";
    public const string PreviewPort = "preview";

    public DatasetNode()
    {
        AddInput(ImagePort, "Image", PortType.Image);
        BuildClassInputs();
        AddOutput(PreviewPort, "Preview", PortType.Image);
        AddOutput(CountPort, "Objects", PortType.Number);
    }

    /// <summary>The id of the input for class <paramref name="index"/>: "objects" (the first, as before), "objects2"...</summary>
    public static string ObjectsPortOf(int index) => index == 0 ? ObjectsPort : $"{ObjectsPort}{index + 1}";

    /// <summary>The class names from the "Classes" text: separated by commas, trimmed, empty ones left out.</summary>
    public static IReadOnlyList<string> ParseClasses(string? text) =>
        (text ?? "").Split(',', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries);

    /// <summary>The classes of the data set, in file order (class 0 first).</summary>
    public IReadOnlyList<string> Classes => ParseClasses(ClassName);

    /// <summary>The class inputs, in class order.</summary>
    public IReadOnlyList<PortDefinition> ClassInputs => Inputs.Where(p => p.Id != ImagePort).ToList();

    /// <summary>
    /// One optional Labels input per class, named after it. Existing ports keep their ids (and wires); a shorter list
    /// removes the last ones - their wires are removed by Graph.DisconnectMissingPorts (the editor calls it).
    /// </summary>
    private void BuildClassInputs()
    {
        IReadOnlyList<string> names = Classes;
        int count = Math.Max(1, names.Count); // at least one input, also while the list is empty
        for (int i = 0; i < count; i++)
        {
            string id = ObjectsPortOf(i), name = i < names.Count ? names[i] : "Objects";
            if (FindInput(id) is not { } port)
            {
                AddInput(id, name, PortType.Labels, optional: true);
            }
            else if (port.DisplayName != name)
            {
                RenamePort(id, input: true, name);
            }
        }
        foreach (PortDefinition extra in ClassInputs.Skip(count).ToList())
        {
            RemovePort(extra.Id, input: true);
        }
    }

    [Param("Folder", Kind = ParamKind.FolderPath,
        Description = "The data set's folder (created if missing): images/, labels/ or annotations/ go inside.")]
    public string? Folder
    {
        get => _folder;
        set => SetParameter(ref _folder, value);
    }
    private string? _folder;

    [Param("Format")]
    public DatasetFormat Format
    {
        get => _format;
        set => SetParameter(ref _format, value);
    }
    private DatasetFormat _format = DatasetFormat.Yolo;

    [Param("Shapes")]
    public AnnotationShape Shapes
    {
        get => _shapes;
        set => SetParameter(ref _shapes, value);
    }
    private AnnotationShape _shapes = AnnotationShape.Boxes;

    /// <remarks>Called ClassName for the project files saved before there were several classes.</remarks>
    [Param("Classes",
        Description = "The classes, separated by commas, e.g. fire, smoke. Each gets its own Objects input. The class number in the " +
                      "files is its position: add new classes at the END, so earlier runs keep their numbers.")]
    public string ClassName
    {
        get => _className;
        set
        {
            if (SetParameter(ref _className, value))
            {
                BuildClassInputs();
            }
        }
    }
    private string _className = "object";

    [Param("Background class",
        Description = "Classification only: the class of images without objects (e.g. no_fire) - a classifier must learn what " +
                      "is NOT fire too. Empty = such images are left out.")]
    public string BackgroundClass
    {
        get => _backgroundClass;
        set => SetParameter(ref _backgroundClass, value);
    }
    private string _backgroundClass = "background";

    /// <summary>The background class's name; null when there is none (empty).</summary>
    public static string? BackgroundOf(string? text) => string.IsNullOrWhiteSpace(text) ? null : text.Trim();

    /// <summary>
    /// Classification: the class of a whole image - the class whose objects cover the most pixels (the lower class
    /// number on a tie), or <paramref name="background"/> when there are no objects (null: the image is left out).
    /// </summary>
    public static string? ImageClass(IReadOnlyList<ClassedObject> objects, IReadOnlyList<string> classes, string? background)
    {
        if (objects.Count == 0)
        {
            return background;
        }
        int best = objects.GroupBy(o => o.Class)
            .Select(g => (Class: g.Key, Pixels: g.Sum(o => (long)o.Object.Area)))
            .OrderByDescending(c => c.Pixels).ThenBy(c => c.Class)
            .First().Class;
        return best < classes.Count ? classes[best] : $"class {best}";
    }

    [Param("Image format", Description = "How the images are saved. JPEG (quality 95) is the usual choice for photos and video frames.")]
    public OutputFormat ImageFormat
    {
        get => _imageFormat;
        set => SetParameter(ref _imageFormat, value);
    }
    private OutputFormat _imageFormat = OutputFormat.Jpeg;

    [Param("Validation (%)", Min = 0, Max = 90,
        Description = "Share of the images that go to the validation split (images/val); the rest is for training.")]
    public int ValidationPercent
    {
        get => _validationPercent;
        set => SetParameter(ref _validationPercent, value);
    }
    private int _validationPercent = 20;

    [Param("Keep together", Min = 1, Max = 10000,
        Description = "Consecutive images that always land in the same split. For video frames use e.g. the frames of a few seconds: " +
                      "neighbouring frames are nearly identical, and one in train with its neighbour in val would make the validation too optimistic.")]
    public int KeepTogether
    {
        get => _keepTogether;
        set => SetParameter(ref _keepTogether, value);
    }
    private int _keepTogether = 1;

    [Param("Seed", Min = 0, Max = 100000, Description = "The same seed gives the same split; change it for a different random split.")]
    public int Seed
    {
        get => _seed;
        set => SetParameter(ref _seed, value);
    }
    private int _seed = 1;

    /// <summary>
    /// The user's corrections of what the pipeline found (Review annotations...): stored as JSON in the project, one
    /// undo step per edit. See <see cref="AnnotationCorrections"/>.
    /// </summary>
    [Param("Corrections", Kind = ParamKind.AnnotationCorrections,
        Description = "Your corrections of the found objects - removed, re-classed, moved, added, images left out. Made in the " +
                      "review window (Review annotations...); a batch run writes the corrected annotations.")]
    public string Corrections
    {
        get => _corrections;
        set
        {
            if (SetParameter(ref _corrections, value ?? ""))
            {
                _parsedCorrections = null; // read again when asked
            }
        }
    }
    private string _corrections = "";
    private AnnotationCorrections? _parsedCorrections;

    /// <summary>The corrections as objects (read from the JSON once per change).</summary>
    public AnnotationCorrections ParsedCorrections => _parsedCorrections ??= AnnotationCorrections.Parse(_corrections);

    // ---- augmentation: extra copies of the training images, with their objects moved along ----

    [Param("Aug: copies", Min = 0, Max = 20,
        Description = "Augmented copies of every TRAINING image (0 = none). Validation images are never augmented: they must stay real pictures.")]
    public int AugmentCopies
    {
        get => _augmentCopies;
        set => SetParameter(ref _augmentCopies, value);
    }
    private int _augmentCopies = 0;

    [Param("Aug: flip", Description = "Mirror left-right in about half of the copies.")]
    public bool AugmentFlip
    {
        get => _augmentFlip;
        set => SetParameter(ref _augmentFlip, value);
    }
    private bool _augmentFlip = true;

    [Param("Aug: rotate (deg)", Min = 0, Max = 45, Description = "Largest rotation, either way. Corners outside the picture become black.")]
    public int AugmentRotate
    {
        get => _augmentRotate;
        set => SetParameter(ref _augmentRotate, value);
    }
    private int _augmentRotate = 10;

    [Param("Aug: zoom (%)", Min = 0, Max = 50, Description = "Largest zoom in or out.")]
    public int AugmentScale
    {
        get => _augmentScale;
        set => SetParameter(ref _augmentScale, value);
    }
    private int _augmentScale = 10;

    [Param("Aug: shift (%)", Min = 0, Max = 30, Description = "Largest shift, as a share of the width and height.")]
    public int AugmentShift
    {
        get => _augmentShift;
        set => SetParameter(ref _augmentShift, value);
    }
    private int _augmentShift = 5;

    [Param("Aug: brightness", Min = 0, Max = 100, Description = "Largest change of brightness, in gray levels (0..255 scale).")]
    public int AugmentBrightness
    {
        get => _augmentBrightness;
        set => SetParameter(ref _augmentBrightness, value);
    }
    private int _augmentBrightness = 20;

    [Param("Aug: contrast (%)", Min = 0, Max = 50, Description = "Largest change of contrast.")]
    public int AugmentContrast
    {
        get => _augmentContrast;
        set => SetParameter(ref _augmentContrast, value);
    }
    private int _augmentContrast = 15;

    [Param("Aug: saturation (%)", Min = 0, Max = 100, Description = "Largest change of colour saturation (colour images).")]
    public int AugmentSaturation
    {
        get => _augmentSaturation;
        set => SetParameter(ref _augmentSaturation, value);
    }
    private int _augmentSaturation = 20;

    [Param("Aug: hue (deg)", Min = 0, Max = 30,
        Description = "Largest hue rotation (colour images). Keep it 0 when the colour IS the class (fire, ripe fruit).")]
    public int AugmentHue
    {
        get => _augmentHue;
        set => SetParameter(ref _augmentHue, value);
    }
    private int _augmentHue = 0;

    [Param("Aug: blur", Min = 0, Max = 5, Description = "Largest Gaussian blur (sigma in pixels): out of focus, motion.")]
    public double AugmentBlur
    {
        get => _augmentBlur;
        set => SetParameter(ref _augmentBlur, value);
    }
    private double _augmentBlur = 1.0;

    [Param("Aug: noise", Min = 0, Max = 30, Description = "Largest Gaussian noise (standard deviation in gray levels): a dark scene, a cheap sensor.")]
    public int AugmentNoise
    {
        get => _augmentNoise;
        set => SetParameter(ref _augmentNoise, value);
    }
    private int _augmentNoise = 5;

    [Param("Aug: min visible (%)", Min = 0, Max = 100,
        Description = "An object moved mostly out of the picture loses its annotation when less than this share of it is left.")]
    public int AugmentMinVisible
    {
        get => _augmentMinVisible;
        set => SetParameter(ref _augmentMinVisible, value);
    }
    private int _augmentMinVisible = 30;

    /// <summary>The "Aug:" parameters as one value for the batch run.</summary>
    public AugmentSettings AugmentSettings() =>
        new(AugmentFlip, AugmentRotate, AugmentScale, AugmentShift, AugmentBrightness, AugmentContrast,
            AugmentSaturation, AugmentHue, AugmentBlur, AugmentNoise, AugmentMinVisible);

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        Mat image = inputs.GetImage(ImagePort);
        IReadOnlyList<PortDefinition> classInputs = ClassInputs;
        var labels = classInputs.Select(p => inputs.TryGetImage(p.Id)).ToList();
        // Checked here, not only in the batch: the editor shows the problem on the node right away.
        for (int i = 0; i < labels.Count; i++)
        {
            if (labels[i] is { } map && map.Size() != image.Size())
            {
                throw new InvalidOperationException($"The objects of '{classInputs[i].DisplayName}' ({map.Width}x{map.Height}) " +
                                                    $"must have the size of the image ({image.Width}x{image.Height}).");
            }
        }
        IReadOnlyList<ClassedObject> objects = Annotations.Extract(labels, Shapes == AnnotationShape.Polygons);
        // Classification: what the image is filed under, written on it.
        string? caption = Format == DatasetFormat.Classification
            ? $"Class: {ImageClass(objects, Classes, BackgroundOf(BackgroundClass)) ?? "(left out)"}"
            : null;
        Annotations.Draw(image, objects, Classes, Shapes == AnnotationShape.Polygons, allOutlines: Format == DatasetFormat.Coco,
            outputs.CreateImage(PreviewPort), caption);
        outputs.SetNumber(CountPort, objects.Count);
    }
}
