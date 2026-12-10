using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.IO;
using VisionNodes.Core.Model;
using VisionNodes.Core.Nodes.Analysis;
using VisionNodes.Core.Nodes.Arithmetic;
using VisionNodes.Core.Nodes.Color;
using VisionNodes.Core.Nodes.Conversion;
using VisionNodes.Core.Nodes.Detection;
using VisionNodes.Core.Nodes.Edges;
using VisionNodes.Core.Nodes.Filters;
using VisionNodes.Core.Nodes.Frequency;
using VisionNodes.Core.Nodes.Geometry;
using VisionNodes.Core.Nodes.Histogram;
using VisionNodes.Core.Nodes.IO;
using VisionNodes.Core.Nodes.Intensity;
using VisionNodes.Core.Nodes.Morphology;
using VisionNodes.Core.Nodes.Noise;
using VisionNodes.Core.Nodes.Scripting;
using VisionNodes.Core.Nodes.Segmentation;
using VisionNodes.Core.Nodes.Thresholding;
using static VisionNodes.Core.Export.Python.PythonCode;

namespace VisionNodes.Core.Export.Python;

/// <summary>A node type's Python translation.</summary>
/// <param name="MayDiffer">Why the script's result may differ from the app's; null = the same pixels and numbers.</param>
internal sealed record PythonEmitter(Action<NodeEmitContext, Node> Emit, string? MayDiffer);

/// <summary>
/// The Python translation of every node type. Each one mirrors its node's Evaluate: the same OpenCV calls with the
/// same arguments, validations that throw where the node throws, and - for longer logic - a helper function
/// (PythonHelpers) that mirrors the C# step by step. Parameters are known at export time, so they are written in
/// as constants (computed in C# where the node computes them, e.g. "2 x radius + 1", so nothing is translated twice).
/// </summary>
/// <remarks>
/// Contract (PythonExportContractTests): every node that can be added to a graph has an emitter here, or is handled
/// by the exporter itself (Load image, Image folder, Output, groups). Fidelity: PythonExportGoldenTests run every
/// emitter in Python and compare with the app, pixel by pixel.
/// </remarks>
internal static class PythonEmitters
{
    private static readonly Dictionary<Type, PythonEmitter> ByType = new();

    public static PythonEmitter? Find(Node node) => ByType.GetValueOrDefault(node.GetType());

    public static IReadOnlyCollection<Type> NodeTypes => ByType.Keys;

    /// <summary>The node types whose translation may give a (slightly) different result, with the reason.</summary>
    public static IReadOnlyDictionary<Type, string> MayDiffer =>
        ByType.Where(p => p.Value.MayDiffer is not null).ToDictionary(p => p.Key, p => p.Value.MayDiffer!);

    private static void Register<TNode>(Action<NodeEmitContext, TNode> emit, string? mayDiffer = null) where TNode : Node =>
        ByType.Add(typeof(TNode), new PythonEmitter((context, node) => emit(context, (TNode)node), mayDiffer));

    // A short alias: most emitters are one line "output = call(input, constants)".
    private static void Assign(NodeEmitContext e, string output, string expression) => e.Line($"{e.Out(output)} = {expression}");

    static PythonEmitters()
    {
        RegisterConversionAndFilters();
        RegisterThresholdsAndEdges();
        RegisterPointOperations();
        RegisterArithmeticAndColor();
        RegisterMorphologyAndNoise();
        RegisterSegmentation();
        RegisterAnalysisAndDetection();
        RegisterGeometry();
        RegisterFrequency();
        RegisterDataset();
        RegisterScripting();
    }

    // ---- scripting ----

    /// <summary>
    /// The node's own code, run by the same conversions as in the app (helper _python_node). In the script it runs as
    /// it is: no worker process, no sandbox, no approval - whoever runs the script runs the code.
    /// </summary>
    private static void RegisterScripting() =>
        Register<PythonNode>((e, n) =>
        {
            if (n.ParsedSignature is not { } signature)
            {
                e.Fail(n.SignatureError ?? "The signature is not valid.");
                return;
            }
            e.Use("_python_node");
            // The code is a module-level constant (named after the node's own name, else its first output), so it
            // reads like the code in the app's editor - see CodeLiteral.
            string code = e.Constant($"{(n.Title.Length > 0 ? n.Title : e.Out(PythonNode.PortId(signature.Outputs[0])))}_code",
                CodeLiteral(n.Code));
            e.Line($"# NOTE: {code} is the node's own Python code. The script runs it directly - without the app's isolation and approval.");
            string inputs = string.Join(", ", signature.Inputs.Select(p => $"{String(p.Name)}: ({e.In(PythonNode.PortId(p))}, {String(p.Type.ToString())})"));
            string outputs = string.Join(", ", signature.Outputs.Select(p => $"({String(p.Name)}, {String(p.Type.ToString())})"));
            string targets = string.Join(", ", signature.Outputs.Select(p => e.Out(PythonNode.PortId(p))));
            // The panel's values of the code's variables - also those equal to the code's, so the script shows them all.
            string variables = string.Join(", ", n.Variables.Select(v => $"{String(v.Name)}: {VariableLiteral(n.ValueOf(v))}"));
            e.Line($"{targets}{(signature.Outputs.Count == 1 ? "," : "")} = _python_node({code}, {{{inputs}}}, [{outputs}], " +
                   $"{Bool(n.Colors == ColorOrder.Rgb)}{(variables.Length > 0 ? $", {{{variables}}}" : "")})");
        });

    /// <summary>
    /// A Python node's code as a Python literal, line by line. Normally a raw triple-quoted string with the code as
    /// it is - the same text as in the app's editor:
    /// <code>
    /// THRESHOLD_CODE = r'''
    /// result = image > limit
    /// '''[1:-1]
    /// </code>
    /// r: backslashes stay as they are (no escaping, "\n" in the code stays the two characters). [1:-1] drops the line
    /// breaks after the opening and before the closing quotes, so the string is exactly the code - whatever its first
    /// and last characters (a ' or \ right before the closing quotes would otherwise break the literal).
    /// Code that cannot be written that way - it contains ''' itself, or control characters - is written as a list
    /// of lines, each an ordinary escaped string: less pleasant to read, but any text is safe in it.
    /// </summary>
    internal static IReadOnlyList<string> CodeLiteral(string code)
    {
        string[] lines = code.ReplaceLineEndings("\n").Split('\n');
        if (!code.Contains("'''", StringComparison.Ordinal) && !code.Any(c => c < ' ' && c is not ('\n' or '\r' or '\t')))
        {
            return ["r'''", .. lines, "'''[1:-1]"];
        }
        return ["\"\\n\".join([", .. lines.Select(line => $"    {String(line)},"), "])"];
    }

    /// <summary>A code variable's value as a Python literal: 2.5, 50, True, "otsu".</summary>
    private static string VariableLiteral(object value) => value switch
    {
        double d => Float(d),
        long l => Int(l),
        bool b => Bool(b),
        _ => String((string)value)
    };

    // ---- data set ----

    /// <summary>
    /// The objects of every class, their preview and their count - what the node computes. Writing a data set needs
    /// the whole run (split, file layout, merged COCO files): that is the app's batch runner, not a node's step.
    /// </summary>
    private static void RegisterDataset() =>
        Register<DatasetNode>((e, n) =>
        {
            e.Use("_dataset_objects");
            e.Use("_dataset_preview");
            bool polygons = n.Shapes == AnnotationShape.Polygons;
            string image = e.In(DatasetNode.ImagePort);
            // One label map per class; None for a class input that is not connected.
            string labels = e.Temp("class_labels"), objects = e.Temp("objects");
            e.Line($"{labels} = [{string.Join(", ", n.ClassInputs.Select(p => e.In(p.Id)))}]");
            e.Line($"if any(m is not None and m.shape[:2] != {image}.shape[:2] for m in {labels}):");
            e.Line("    raise ValueError(\"Dataset: the objects must have the size of the image.\")");
            e.Line("# The data set itself (YOLO / COCO files) is written by the app's batch run, not by this script.");
            e.Line($"{objects} = _dataset_objects({labels}, {Bool(polygons)})");
            string names = $"[{string.Join(", ", n.Classes.Select(String))}]";
            // Classification: the class the image is filed under, written on the preview (as the app does).
            string caption = n.Format == DatasetFormat.Classification
                ? $", \"Class: \" + (_image_class({objects}, {names}, {String(DatasetNode.BackgroundOf(n.BackgroundClass))}) or \"(left out)\")"
                : "";
            Assign(e, DatasetNode.PreviewPort, $"_dataset_preview({image}, {objects}, {names}, " +
                                               $"{Bool(polygons)}, {Bool(n.Format == DatasetFormat.Coco)}{caption})");
            Assign(e, DatasetNode.CountPort, $"float(len({objects}))");
        });

    // ---- conversion, filters ----

    private static void RegisterConversionAndFilters()
    {
        Register<GrayscaleNode>((e, n) =>
        {
            e.Use("_to_gray");
            Assign(e, GrayscaleNode.OutputPort, $"_to_gray({e.In(GrayscaleNode.InputPort)})");
        });

        Register<MedianBlurNode>((e, n) =>
            Assign(e, MedianBlurNode.OutputPort, $"cv2.medianBlur({e.In(MedianBlurNode.InputPort)}, {Int(2 * n.Radius + 1)})"));

        Register<BilateralFilterNode>((e, n) =>
        {
            string input = e.In(BilateralFilterNode.InputPort);
            e.Use("_channels");
            e.Line($"if _channels({input}) == 4:");
            e.Line("    raise ValueError(\"Bilateral filter does not support images with transparency (4 channels).\")");
            int diameter = n.Radius == 0 ? 0 : 2 * n.Radius + 1;
            Assign(e, BilateralFilterNode.OutputPort,
                $"cv2.bilateralFilter({input}, {Int(diameter)}, {Float(n.SigmaColor)}, {Float(n.SigmaSpace)})");
        });

        Register<ConvolutionNode>((e, n) =>
        {
            double[,] weights;
            try
            {
                weights = KernelText.Parse(n.Kernel, "Kernel");
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            double scale = 1;
            if (n.Normalize)
            {
                double sum = weights.Cast<double>().Sum();
                scale = sum != 0 ? 1 / sum : 1;
            }
            // The app builds a float32 kernel from weight x scale: the same float32 values here.
            string kernel = e.Temp($"{e.Out(ConvolutionNode.OutputPort)}_kernel");
            e.Line($"{kernel} = np.array({Matrix(weights, w => Float((float)(w * scale)))}, dtype=np.float32)");
            Assign(e, ConvolutionNode.OutputPort,
                $"cv2.filter2D({e.In(ConvolutionNode.InputPort)}, -1, {kernel}, delta={Int(n.Offset)})");
        });

        Register<GaussianBlurNode>((e, n) =>
        {
            int size = n.KernelRadius == 0 ? 0 : 2 * n.KernelRadius + 1;
            Assign(e, GaussianBlurNode.OutputPort,
                $"cv2.GaussianBlur({e.In(GaussianBlurNode.InputPort)}, ({Int(size)}, {Int(size)}), {Float(n.Sigma)})");
        });

        Register<SharpenNode>((e, n) =>
        {
            e.Use("_sharpen");
            Assign(e, SharpenNode.OutputPort,
                $"_sharpen({e.In(SharpenNode.InputPort)}, {Float(n.Amount)}, {Float(n.Radius)}, {Int(n.Threshold)})");
        });
    }

    // ---- thresholds, edges ----

    private static void RegisterThresholdsAndEdges()
    {
        static string BinaryType(ThresholdNodeBase n) => n.Invert ? "cv2.THRESH_BINARY_INV" : "cv2.THRESH_BINARY";

        Register<FixedThresholdNode>((e, n) =>
            e.Line($"_, {e.Out(ThresholdNodeBase.MaskPort)} = cv2.threshold({e.In(ThresholdNodeBase.InputPort)}, " +
                   $"{Int(n.Threshold)}, 255, {BinaryType(n)})"));

        Register<OtsuThresholdNode>((e, n) =>
            e.Line($"{e.Out(OtsuThresholdNode.ThresholdPort)}, {e.Out(ThresholdNodeBase.MaskPort)} = " +
                   $"cv2.threshold({e.In(ThresholdNodeBase.InputPort)}, 0, 255, {BinaryType(n)} | cv2.THRESH_OTSU)"));

        Register<AdaptiveThresholdNode>((e, n) =>
        {
            string method = n.Method == AdaptiveMethod.Mean ? "cv2.ADAPTIVE_THRESH_MEAN_C" : "cv2.ADAPTIVE_THRESH_GAUSSIAN_C";
            Assign(e, ThresholdNodeBase.MaskPort, $"cv2.adaptiveThreshold({e.In(ThresholdNodeBase.InputPort)}, 255, " +
                                                  $"{method}, {BinaryType(n)}, {Int(2 * n.BlockRadius + 1)}, {Float(n.C)})");
        });

        Register<SobelNode>((e, n) =>
        {
            e.Use("_derivative");
            string input = e.In(SobelNode.InputPort);
            string size = Int(Derivatives.ToKernelSize(n.Kernel)); // -1 = Scharr (cv2.FILTER_SCHARR)
            if (n.Output == GradientOutput.Magnitude)
            {
                e.Use("_convert_scale");
                Assign(e, SobelNode.OutputPort, $"_convert_scale(cv2.magnitude(_derivative({input}, 1, 0, {size}), " +
                                                $"_derivative({input}, 0, 1, {size})), {Float(n.Gain)})");
            }
            else
            {
                (int dx, int dy) = n.Output == GradientOutput.X ? (1, 0) : (0, 1);
                Assign(e, SobelNode.OutputPort,
                    $"cv2.convertScaleAbs(_derivative({input}, {dx}, {dy}, {size}), alpha={Float(n.Gain)})");
            }
        });

        Register<LaplacianNode>((e, n) =>
        {
            e.Use("_derivative");
            string input = e.In(LaplacianNode.InputPort);
            int size = n.Kernel switch
            {
                LaplacianKernel.Size3x3 => 1,
                LaplacianKernel.Smoothed3x3 => 3,
                _ => 5
            };
            Assign(e, LaplacianNode.OutputPort, $"cv2.convertScaleAbs(_derivative({input}, 2, 0, {size}) + " +
                                                $"_derivative({input}, 0, 2, {size}), alpha={Float(n.Gain)})");
        });

        Register<CannyNode>((e, n) =>
        {
            double low = Math.Min(n.LowThreshold, n.HighThreshold), high = Math.Max(n.LowThreshold, n.HighThreshold);
            Assign(e, CannyNode.OutputPort, $"cv2.Canny({e.In(CannyNode.InputPort)}, {Float(low)}, {Float(high)}, " +
                                            $"apertureSize=3, L2gradient={Bool(n.L2Gradient)})");
        });
    }

    // ---- point operations, histogram ----

    private static void RegisterPointOperations()
    {
        Register<BrightnessContrastNode>((e, n) =>
        {
            e.Use("_convert_scale");
            Assign(e, BrightnessContrastNode.OutputPort, $"_convert_scale({e.In(BrightnessContrastNode.InputPort)}, " +
                                                         $"{Float(n.Contrast)}, {Float(128 * (1 - n.Contrast) + n.Brightness)})");
        });

        // Look-up tables: the formula of the app's transfer function over the levels 0..255.
        void Lut(NodeEmitContext e, string table)
        {
            e.Use("_lookup_table");
            Assign(e, LookupTableNode.OutputPort, $"cv2.LUT({e.In(LookupTableNode.InputPort)}, {table})");
        }

        Register<GammaNode>((e, n) => Lut(e, $"_lookup_table(255 * (np.arange(256) / 255.0) ** {Float(n.Gamma)})"));

        Register<LogTransformNode>((e, n) =>
        {
            e.Import("import math");
            Lut(e, n.Direction == LogDirection.Log
                ? "_lookup_table(255 / math.log(256) * np.log(1 + np.arange(256)))"
                : "_lookup_table(np.exp(np.arange(256) / (255 / math.log(256))) - 1)");
        });

        Register<ToneCurveNode>((e, n) =>
        {
            (int In, int Out)[] points;
            try
            {
                points = CurveText.Parse(n.Points, "Points");
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            e.Use("_curve_table");
            Assign(e, LookupTableNode.OutputPort, $"cv2.LUT({e.In(LookupTableNode.InputPort)}, _curve_table([" +
                                                  string.Join(", ", points.Select(p => $"({p.In}, {p.Out})")) + "]))");
        });

        Register<PosterizeNode>((e, n) =>
            Lut(e, $"_lookup_table(np.arange(256) * {Int(n.Levels)} // 256 * 255.0 / {Int(n.Levels - 1)})"));

        Register<BitPlaneNode>((e, n) =>
            Assign(e, BitPlaneNode.OutputPort,
                $"np.where(({e.In(BitPlaneNode.InputPort)} & {Int(1 << n.Bit)}) != 0, 255, 0).astype(np.uint8)"));

        Register<HistogramAdjustNode>((e, n) =>
        {
            string input = e.In(HistogramAdjustNode.InputPort);
            string expression = n.Operation switch
            {
                HistogramOperation.Normalize =>
                    $"cv2.normalize({input}, None, {Int(Math.Min(n.Low, n.High))}, {Int(Math.Max(n.Low, n.High))}, cv2.NORM_MINMAX)",
                HistogramOperation.Equalize => $"cv2.equalizeHist({input})",
                _ => $"cv2.createCLAHE(clipLimit={Float(n.ClipLimit)}, tileGridSize=({Int(n.Tiles)}, {Int(n.Tiles)})).apply({input})"
            };
            Assign(e, HistogramAdjustNode.OutputPort, expression);
        });

        Register<HistogramPlotNode>((e, n) =>
        {
            e.Use("_histogram_plot");
            Assign(e, HistogramPlotNode.OutputPort, $"_histogram_plot({e.In(HistogramPlotNode.InputPort)})");
        });
    }

    // ---- arithmetic, colour ----

    private static void RegisterArithmeticAndColor()
    {
        Register<ArithmeticNode>((e, n) =>
        {
            e.Use("_require_same_size");
            e.Use("_same_channels");
            string a = e.In(ArithmeticNode.InputA), b = e.In(ArithmeticNode.InputB);
            string left = e.Temp($"{e.Out(ArithmeticNode.OutputPort)}_a"), right = e.Temp($"{e.Out(ArithmeticNode.OutputPort)}_b");
            e.Line($"_require_same_size({a}, \"A\", {b}, \"B\")");
            e.Line($"{left}, {right} = _same_channels({a}, {b})");
            Assign(e, ArithmeticNode.OutputPort, n.Operation switch
            {
                ArithmeticOperation.Add => $"cv2.add({left}, {right})",
                ArithmeticOperation.Subtract => $"cv2.subtract({left}, {right})",
                ArithmeticOperation.Difference => $"cv2.absdiff({left}, {right})",
                ArithmeticOperation.Multiply => $"cv2.multiply({left}, {right}, scale=1.0 / 255)",
                ArithmeticOperation.Blend => $"cv2.addWeighted({left}, {Float(1 - n.Weight)}, {right}, {Float(n.Weight)}, 0)",
                ArithmeticOperation.Minimum => $"cv2.min({left}, {right})",
                _ => $"cv2.max({left}, {right})"
            });
        });

        Register<MaskLogicNode>((e, n) =>
        {
            e.Use("_require_same_size");
            string a = e.In(MaskLogicNode.InputA), b = e.In(MaskLogicNode.InputB);
            e.Line($"_require_same_size({a}, \"A\", {b}, \"B\")");
            Assign(e, MaskLogicNode.OutputPort, n.Operation switch
            {
                MaskLogicOperation.And => $"cv2.bitwise_and({a}, {b})",
                MaskLogicOperation.Or => $"cv2.bitwise_or({a}, {b})",
                MaskLogicOperation.Xor => $"cv2.bitwise_xor({a}, {b})",
                _ => $"cv2.bitwise_and({a}, cv2.bitwise_not({b}))"
            });
        });

        Register<InvertNode>((e, n) => Assign(e, InvertNode.OutputPort, $"cv2.bitwise_not({e.In(InvertNode.InputPort)})"));

        Register<ApplyMaskNode>((e, n) =>
        {
            e.Use("_require_same_size");
            string image = e.In(ApplyMaskNode.ImagePort), mask = e.In(ApplyMaskNode.MaskPort), output = e.Out(ApplyMaskNode.OutputPort);
            e.Line($"_require_same_size({image}, \"Image\", {mask}, \"Mask\")");
            e.Line($"{output} = np.full_like({image}, {(n.Background == MaskBackground.White ? 255 : 0)})");
            e.Line($"{output}[{mask} != 0] = {image}[{mask} != 0]");
        });

        Register<ColorSpaceNode>((e, n) =>
        {
            e.Use("_with_channels");
            Assign(e, ColorSpaceNode.OutputPort,
                $"cv2.cvtColor(_with_channels({e.In(ColorSpaceNode.InputPort)}, 3), {ColorCode(ColorSpaces.Code(n.Space, n.Direction))})");
        });

        Register<SplitChannelsNode>((e, n) =>
        {
            e.Use("_with_channels");
            e.Line($"{string.Join(", ", SplitChannelsNode.OutputPorts.Select(e.Out))} = " +
                   $"cv2.split(_with_channels({e.In(SplitChannelsNode.InputPort)}, 3))");
        });

        Register<MergeChannelsNode>((e, n) =>
        {
            e.Use("_require_same_size");
            string[] c = MergeChannelsNode.InputPorts.Select(e.In).ToArray();
            e.Line($"_require_same_size({c[0]}, \"1\", {c[1]}, \"2\")");
            e.Line($"_require_same_size({c[0]}, \"1\", {c[2]}, \"3\")");
            Assign(e, MergeChannelsNode.OutputPort, $"cv2.merge([{c[0]}, {c[1]}, {c[2]}])");
        });

        Register<ColorThresholdNode>((e, n) =>
        {
            e.Use("_with_channels");
            string values = e.Temp($"{e.Out(ColorThresholdNode.OutputPort)}_{n.Space.ToString().ToLowerInvariant()}");
            e.Line($"{values} = cv2.cvtColor(_with_channels({e.In(ColorThresholdNode.InputPort)}, 3), " +
                   $"{ColorCode(ColorSpaces.Code(n.Space, ColorDirection.ToSpace))})");
            (int min2, int max2) = (Math.Min(n.Min2, n.Max2), Math.Max(n.Min2, n.Max2));
            (int min3, int max3) = (Math.Min(n.Min3, n.Max3), Math.Max(n.Min3, n.Max3));
            string output = e.Out(ColorThresholdNode.OutputPort);
            if (n.Space is ColorSpace.Hsv or ColorSpace.Hls && n.Min1 > n.Max1)
            {
                // A hue range across 0 (red: 170 .. 10): two ranges, joined.
                e.Line($"{output} = cv2.bitwise_or(cv2.inRange({values}, (0, {min2}, {min3}), ({n.Max1}, {max2}, {max3})),");
                e.Line($"    cv2.inRange({values}, ({n.Min1}, {min2}, {min3}), (179, {max2}, {max3})))");
            }
            else
            {
                (int min1, int max1) = (Math.Min(n.Min1, n.Max1), Math.Max(n.Min1, n.Max1));
                e.Line($"{output} = cv2.inRange({values}, ({min1}, {min2}, {min3}), ({max1}, {max2}, {max3}))");
            }
        });
    }

    // ---- morphology, noise ----

    private static void RegisterMorphologyAndNoise()
    {
        Register<MorphologyNode>((e, n) =>
        {
            string operation = n.Operation switch
            {
                MorphologyOperation.Erode => "cv2.MORPH_ERODE",
                MorphologyOperation.Dilate => "cv2.MORPH_DILATE",
                MorphologyOperation.Open => "cv2.MORPH_OPEN",
                MorphologyOperation.Close => "cv2.MORPH_CLOSE",
                MorphologyOperation.Gradient => "cv2.MORPH_GRADIENT",
                MorphologyOperation.TopHat => "cv2.MORPH_TOPHAT",
                _ => "cv2.MORPH_BLACKHAT"
            };
            string shape = n.Shape switch
            {
                StructuringElementShape.Rectangle => "cv2.MORPH_RECT",
                StructuringElementShape.Ellipse => "cv2.MORPH_ELLIPSE",
                _ => "cv2.MORPH_CROSS"
            };
            string size = Int(2 * n.Radius + 1);
            Assign(e, MorphologyNode.OutputPort, $"cv2.morphologyEx({e.In(MorphologyNode.InputPort)}, {operation}, " +
                                                 $"cv2.getStructuringElement({shape}, ({size}, {size})), iterations={Int(n.Iterations)})");
        });

        Register<FillHolesNode>((e, n) =>
        {
            e.Use("_fill_holes");
            Assign(e, FillHolesNode.OutputPort, $"_fill_holes({e.In(FillHolesNode.InputPort)})");
        });

        Register<ThinningNode>((e, n) =>
            Assign(e, ThinningNode.OutputPort, $"cv2.ximgproc.thinning({e.In(ThinningNode.InputPort)}, thinningType=" +
                                               (n.Method == ThinningMethod.ZhangSuen
                                                   ? "cv2.ximgproc.THINNING_ZHANGSUEN)"
                                                   : "cv2.ximgproc.THINNING_GUOHALL)")));

        Register<HitOrMissNode>((e, n) =>
        {
            List<int[,]> templates;
            try
            {
                templates = n.Pattern switch
                {
                    HitOrMissPattern.IsolatedPoints => [HitOrMissNode.IsolatedPointTemplate()],
                    HitOrMissPattern.EndPoints => HitOrMissNode.EndPointTemplates(),
                    HitOrMissPattern.BranchPoints => HitOrMissNode.BranchPointTemplates(),
                    _ => n.Rotations
                        ? HitOrMissNode.WithRotations(HitOrMissNode.ParseKernel(n.CustomKernel))
                        : [HitOrMissNode.ParseKernel(n.CustomKernel)]
                };
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            e.Use("_hit_or_miss");
            string kernels = e.Temp($"{e.Out(HitOrMissNode.OutputPort)}_kernels");
            e.Line($"{kernels} = [  # 1 = foreground, -1 = background, 0 = any");
            foreach (int[,] template in templates)
            {
                e.Line($"    np.array({Matrix(template, v => Int(v))}, dtype=np.int32),");
            }
            e.Line("]");
            Assign(e, HitOrMissNode.OutputPort, $"_hit_or_miss({e.In(HitOrMissNode.InputPort)}, {kernels})");
        });

        Register<AddNoiseNode>((e, n) =>
        {
            e.Use("_add_noise");
            Assign(e, AddNoiseNode.OutputPort, $"_add_noise({e.In(AddNoiseNode.InputPort)}, " +
                                               $"{String(n.Kind.ToString().ToLowerInvariant())}, {Float(n.Sigma)}, {Int(n.Seed)})");
        });

        Register<SaltAndPepperNode>((e, n) =>
        {
            e.Use("_salt_and_pepper");
            Assign(e, SaltAndPepperNode.OutputPort, $"_salt_and_pepper({e.In(SaltAndPepperNode.InputPort)}, " +
                                                    $"{Float(n.Amount)}, {Float(n.SaltShare)}, {Int(n.Seed)})");
        });

        Register<NonLocalMeansNode>((e, n) =>
        {
            if (n.SearchRadius < n.PatchRadius)
            {
                e.Fail("Search radius must be at least the patch radius.");
                return;
            }
            e.Use("_denoise_nlm");
            Assign(e, NonLocalMeansNode.OutputPort, $"_denoise_nlm({e.In(NonLocalMeansNode.InputPort)}, " +
                                                    $"{Float(n.Strength)}, {Float(n.ColourStrength)}, " +
                                                    $"{Int(2 * n.PatchRadius + 1)}, {Int(2 * n.SearchRadius + 1)})");
        });

        Register<InpaintNode>((e, n) =>
        {
            string image = e.In(InpaintNode.ImagePort), mask = e.In(InpaintNode.MaskPort);
            if (n.Method is InpaintAlgorithm.Telea or InpaintAlgorithm.NavierStokes)
            {
                e.Use("_inpaint");
                Assign(e, InpaintNode.OutputPort,
                    $"_inpaint({image}, {mask}, telea={Bool(n.Method == InpaintAlgorithm.Telea)}, radius={Float(n.Radius)})");
            }
            else
            {
                // A separate helper: only this one needs opencv-contrib (xphoto) - and gets the note about it.
                e.Use("_inpaint_fsr");
                Assign(e, InpaintNode.OutputPort, $"_inpaint_fsr({image}, {mask}, best={Bool(n.Method == InpaintAlgorithm.FsrBest)})");
            }
        });
    }

    // ---- segmentation ----

    private static void RegisterSegmentation()
    {
        static string Neighbours(Connectivity c) => c == Connectivity.Four ? "4" : "8";

        Register<DrawMaskNode>((e, n) =>
        {
            IReadOnlyList<MaskStroke> strokes;
            try
            {
                strokes = MaskStrokes.Parse(n.Strokes);
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            e.Use("_draw_mask");
            // The strokes as data, one line each: (value, radius, points) - 255 paints, 0 erases.
            string list = e.Temp($"{e.Out(DrawMaskNode.OutputPort)}_strokes");
            e.Line($"{list} = [  # (255 = paint / 0 = erase, radius, points)");
            foreach (MaskStroke stroke in strokes)
            {
                e.Line($"    ({(stroke.Erase ? 0 : 255)}, {Int(stroke.Radius)}, [{string.Join(", ", stroke.Points.Select(p => $"({Int(p.X)}, {Int(p.Y)})"))}]),");
            }
            e.Line("]");
            Assign(e, DrawMaskNode.OutputPort, $"_draw_mask({e.In(DrawMaskNode.InputPort)}, {list}, invert={Bool(n.Invert)})");
        });

        Register<KMeansNode>((e, n) =>
        {
            e.Use("_kmeans");
            e.Line($"{e.Out(KMeansNode.LabelsPort)}, {e.Out(KMeansNode.PosterizedPort)} = " +
                   $"_kmeans({e.In(KMeansNode.InputPort)}, {Int(n.Clusters)}, {Int(n.Attempts)})");
        });

        Register<RegionGrowingNode>((e, n) =>
        {
            List<(int X, int Y)> seeds;
            try
            {
                seeds = PointListText.Parse(n.Seeds, "Seeds");
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            e.Use("_region_growing");
            Assign(e, RegionGrowingNode.OutputPort, $"_region_growing({e.In(RegionGrowingNode.InputPort)}, " +
                                                    $"[{string.Join(", ", seeds.Select(s => $"({s.X}, {s.Y})"))}], " +
                                                    $"{Int(n.Tolerance)}, {Bool(n.Mode == GrowingMode.Fixed)}, {Neighbours(n.Connectivity)})");
        });

        Register<GrabCutNode>((e, n) =>
        {
            e.Use("_grabcut");
            Assign(e, GrabCutNode.OutputPort, $"_grabcut({e.In(GrabCutNode.InputPort)}, " +
                                              $"({n.BoxX}, {n.BoxY}, {n.BoxWidth}, {n.BoxHeight}), {Int(n.Iterations)})");
        });

        Register<ActiveContourNode>((e, n) =>
        {
            e.Use("_active_contour");
            string[] outputs = [ActiveContourNode.MaskPort, ActiveContourNode.OverlayPort, ActiveContourNode.ForcePort,
                ActiveContourNode.IterationsPort];
            string force = n.Force == SnakeForce.Edge ? "edge" : "gvf";
            e.Line($"{string.Join(", ", outputs.Select(e.Out))} = _active_contour(");
            e.Line($"    {e.In(ActiveContourNode.InputPort)}, {e.In(ActiveContourNode.StartPort)}, " +
                   $"({Int(n.BoxX)}, {Int(n.BoxY)}, {Int(n.BoxWidth)}, {Int(n.BoxHeight)}), {Int(n.Points)}, {String(force)},");
            e.Line($"    sigma={Float(n.Sigma)}, alpha={Float(n.Alpha)}, beta={Float(n.Beta)}, gamma={Float(n.Gamma)}, " +
                   $"edge_weight={Float(n.EdgeWeight)}, line_weight={Float(n.LineWeight)}, balloon={Float(n.Balloon)},");
            e.Line($"    max_move={Float(n.MaxMove)}, iterations={Int(n.Iterations)}, convergence={Float(n.Convergence)}, " +
                   $"gvf_mu={Float(n.GvfMu)}, gvf_iterations={Int(n.GvfIterations)})");
        });

        Register<LevelSetNode>((e, n) =>
        {
            e.Use("_level_set");
            string[] outputs = [LevelSetNode.MaskPort, LevelSetNode.OverlayPort, LevelSetNode.StoppingPort, LevelSetNode.IterationsPort];
            string model = n.Model == LevelSetModel.ChanVese ? "chan-vese" : "geodesic";
            string start = n.Start == LevelSetStart.Box ? "box" : "checkerboard";
            e.Line($"{string.Join(", ", outputs.Select(e.Out))} = _level_set(");
            e.Line($"    {e.In(LevelSetNode.InputPort)}, {e.In(LevelSetNode.StartPort)}, {String(model)}, {String(start)}, " +
                   $"({Int(n.BoxX)}, {Int(n.BoxY)}, {Int(n.BoxWidth)}, {Int(n.BoxHeight)}), {Int(n.SquareSize)},");
            e.Line($"    iterations={Int(n.Iterations)}, smoothing={Int(n.Smoothing)}, lambda1={Float(n.Lambda1)}, lambda2={Float(n.Lambda2)}, " +
                   $"balloon={Float(n.Balloon)},");
            e.Line($"    edge_sigma={Float(n.EdgeSigma)}, edge_alpha={Float(n.EdgeAlpha)}, threshold={Float(n.Threshold)})");
        });

        Register<SaliencyNode>((e, n) =>
        {
            e.Use("_saliency");
            e.Line($"{e.Out(SaliencyNode.MapPort)}, {e.Out(SaliencyNode.MaskPort)} = _saliency({e.In(SaliencyNode.InputPort)}, " +
                   (n.Method == SaliencyMethod.SpectralResidual ? "\"spectral_residual\")" : "\"fine_grained\")"));
        });

        Register<ConnectedComponentsNode>((e, n) =>
        {
            string count = e.Temp($"{e.Out(ConnectedComponentsNode.LabelsPort)}_count");
            e.Line($"{count}, {e.Out(ConnectedComponentsNode.LabelsPort)} = cv2.connectedComponents(" +
                   $"{e.In(ConnectedComponentsNode.InputPort)}, connectivity={Neighbours(n.Connectivity)}, ltype=cv2.CV_32S)");
            Assign(e, ConnectedComponentsNode.CountPort, $"float({count} - 1)  # without the background");
        });

        Register<RemoveSmallObjectsNode>((e, n) =>
        {
            e.Use("_remove_small_objects");
            Assign(e, RemoveSmallObjectsNode.OutputPort, $"_remove_small_objects({e.In(RemoveSmallObjectsNode.InputPort)}, " +
                                                         $"{Int(n.MinimumArea)}, {Neighbours(n.Connectivity)})");
        });

        Register<SelectLabelsNode>((e, n) =>
        {
            string labels = e.In(SelectLabelsNode.InputPort);
            if (n.Selection is LabelSelection.Largest or LabelSelection.NearestToCentre)
            {
                // "& > 0": with no object the picked label is 0, which must not select the background.
                e.Use("_pick_label");
                string picked = $"_pick_label({labels}, {Bool(n.Selection == LabelSelection.NearestToCentre)})";
                Assign(e, SelectLabelsNode.OutputPort, $"np.where(({labels} == {picked}) & ({labels} > 0), 255, 0).astype(np.uint8)");
                return;
            }
            Assign(e, SelectLabelsNode.OutputPort, n.Selection == LabelSelection.All
                ? $"np.where({labels} > 0, 255, 0).astype(np.uint8)"
                : $"np.where(({labels} >= {Int(Math.Min(n.From, n.To))}) & ({labels} <= {Int(Math.Max(n.From, n.To))}), " +
                  "255, 0).astype(np.uint8)");
        });

        Register<ColorizeLabelsNode>((e, n) =>
        {
            e.Use("_colorize_labels");
            Assign(e, ColorizeLabelsNode.OutputPort, $"_colorize_labels({e.In(ColorizeLabelsNode.InputPort)})");
        });

        Register<DistanceTransformNode>((e, n) =>
        {
            e.Use("_distance_transform");
            (string type, string mask) = n.Metric switch
            {
                DistanceMetric.Euclidean => ("cv2.DIST_L2", "cv2.DIST_MASK_PRECISE"),
                DistanceMetric.CityBlock => ("cv2.DIST_L1", "cv2.DIST_MASK_3"),
                _ => ("cv2.DIST_C", "cv2.DIST_MASK_3")
            };
            e.Line($"{e.Out(DistanceTransformNode.OutputPort)}, {e.Out(DistanceTransformNode.MaxPort)} = " +
                   $"_distance_transform({e.In(DistanceTransformNode.InputPort)}, {type}, {mask}, {Bool(n.Normalize)}, {Float(n.Scale)})");
        });

        Register<WatershedNode>((e, n) =>
        {
            e.Use("_watershed");
            Assign(e, WatershedNode.OutputPort, $"_watershed({e.In(WatershedNode.ImagePort)}, {e.In(WatershedNode.SeedsPort)}, " +
                                                $"{e.In(WatershedNode.MaskPort)})");
        });

        Register<LabelOverlayNode>((e, n) =>
        {
            e.Use("_label_overlay");
            Assign(e, LabelOverlayNode.OutputPort, $"_label_overlay({e.In(LabelOverlayNode.ImagePort)}, " +
                                                   $"{e.In(LabelOverlayNode.LabelsPort)}, {Float(n.Opacity)}, {Int(n.Outline)}, {Bool(n.Numbers)})");
        });
    }

    // ---- analysis, detection ----

    private static void RegisterAnalysisAndDetection()
    {
        Register<CompareNode>((e, n) =>
        {
            e.Use("_compare");
            string[] outputs = [CompareNode.DifferencePort, CompareNode.PsnrPort, CompareNode.SsimPort, CompareNode.MsePort,
                CompareNode.MaxPort, CompareNode.ChangedPort];
            e.Line($"{string.Join(", ", outputs.Select(e.Out))} = _compare({e.In(CompareNode.InputA)}, " +
                   $"{e.In(CompareNode.InputB)}, {Int(n.Tolerance)})");
        });

        Register<EvaluateSegmentationNode>((e, n) =>
        {
            e.Use("_evaluate_segmentation");
            string[] outputs = [EvaluateSegmentationNode.ComparisonPort, EvaluateSegmentationNode.F1Port,
                EvaluateSegmentationNode.PrecisionPort, EvaluateSegmentationNode.RecallPort, EvaluateSegmentationNode.CorrectPort,
                EvaluateSegmentationNode.WrongPort, EvaluateSegmentationNode.MissedPort, EvaluateSegmentationNode.MeanIoUPort,
                EvaluateSegmentationNode.PixelIoUPort];
            e.Line($"{string.Join(", ", outputs.Select(e.Out))} = _evaluate_segmentation({e.In(EvaluateSegmentationNode.FoundPort)}, " +
                   $"{e.In(EvaluateSegmentationNode.TruthPort)}, {Float(n.IoUThreshold)})");
            e.Use("_segmentation_overlap");
            string[] overlap = [EvaluateSegmentationNode.DicePort, EvaluateSegmentationNode.AreaDifferencePort,
                EvaluateSegmentationNode.AreaDifferencePercentPort, EvaluateSegmentationNode.HausdorffPort,
                EvaluateSegmentationNode.Hausdorff95Port];
            e.Line($"{string.Join(", ", overlap.Select(e.Out))} = _segmentation_overlap({e.In(EvaluateSegmentationNode.FoundPort)}, " +
                   $"{e.In(EvaluateSegmentationNode.TruthPort)})");
        });

        Register<ContoursNode>((e, n) =>
        {
            e.Use("_contours_overlay");
            string shape = n.Shape switch
            {
                ContourShape.Contour => "contour",
                ContourShape.ConvexHull => "convex_hull",
                ContourShape.Polygon => "polygon",
                ContourShape.BoundingBox => "bounding_box",
                ContourShape.RotatedBox => "rotated_box",
                ContourShape.EnclosingCircle => "enclosing_circle",
                _ => "ellipse"
            };
            string colour = n.Color switch
            {
                OverlayColor.PerObject => "None",  // None = every object in its label colour
                OverlayColor.Red => "(0, 0, 255)",
                OverlayColor.Green => "(0, 255, 0)",
                OverlayColor.Blue => "(255, 0, 0)",
                OverlayColor.Yellow => "(0, 255, 255)",
                _ => "(255, 255, 255)"
            };
            Assign(e, ContoursNode.OutputPort, $"_contours_overlay({e.In(ContoursNode.ImagePort)}, {e.In(ContoursNode.MaskPort)}, " +
                                               $"\"{shape}\", {colour}, {Int(n.Thickness)}, {Bool(n.Holes)}, {Float(n.Precision)})");
        });

        Register<MeasureObjectsNode>((e, n) =>
        {
            e.Use("_measure_objects");
            string[] outputs = [MeasureObjectsNode.CountPort, MeasureObjectsNode.TotalAreaPort, MeasureObjectsNode.MeanAreaPort,
                MeasureObjectsNode.MeanPerimeterPort];
            e.Line($"{string.Join(", ", outputs.Select(e.Out))} = _measure_objects({e.In(MeasureObjectsNode.InputPort)})");
        });

        Register<ObjectFeaturesNode>((e, n) =>
        {
            e.Use("_object_features");
            string table = e.Out(ObjectFeaturesNode.TablePort);
            Assign(e, ObjectFeaturesNode.TablePort, $"_object_features({e.In(ObjectFeaturesNode.InputPort)}, {Bool(n.HuMoments)})");
            Assign(e, ObjectFeaturesNode.CountPort, $"float(len({table}.rows))");
        });

        Register<FilterObjectsNode>((e, n) =>
        {
            e.Use("_filter_objects");
            double low = Math.Min(n.Minimum, n.Maximum), high = Math.Max(n.Minimum, n.Maximum);
            e.Line($"{e.Out(FilterObjectsNode.OutputPort)}, {e.Out(FilterObjectsNode.CountPort)} = _filter_objects(" +
                   $"{e.In(FilterObjectsNode.LabelsPort)}, {e.In(FilterObjectsNode.TablePort)}, " +
                   $"{String(FilterObjectsNode.ColumnOf(n.Feature))}, {Float(low)}, {Float(high)})");
        });

        Register<HoughLinesNode>((e, n) =>
        {
            e.Use("_hough_lines");
            e.Line($"{e.Out(HoughLinesNode.OutputPort)}, {e.Out(HoughLinesNode.CountPort)}, {e.Out(HoughLinesNode.TablePort)} = " +
                   $"_hough_lines({e.In(HoughLinesNode.EdgesPort)}, {e.In(HoughLinesNode.ImagePort)}, {Int(n.Votes)}, " +
                   $"{Int(n.MinLength)}, {Int(n.MaxGap)}, {Int(n.Thickness)})");
        });

        Register<HoughCirclesNode>((e, n) =>
        {
            e.Use("_hough_circles");
            e.Line($"{e.Out(HoughCirclesNode.OutputPort)}, {e.Out(HoughCirclesNode.CountPort)}, {e.Out(HoughCirclesNode.TablePort)} = " +
                   $"_hough_circles({e.In(HoughCirclesNode.InputPort)}, {Int(n.MinDistance)}, {Int(n.EdgeThreshold)}, " +
                   $"{Int(n.Votes)}, {Int(n.MinRadius)}, {Int(n.MaxRadius)})");
        });

        Register<CornersNode>((e, n) =>
        {
            e.Use("_corners");
            e.Line($"{e.Out(CornersNode.OutputPort)}, {e.Out(CornersNode.CountPort)}, {e.Out(CornersNode.TablePort)} = " +
                   $"_corners({e.In(CornersNode.InputPort)}, {Int(n.MaxCorners)}, {Float(n.Quality)}, {Int(n.MinDistance)}, " +
                   $"{Bool(n.Method == CornerMethod.Harris)})");
        });

        Register<TemplateMatchNode>((e, n) =>
        {
            e.Use("_template_match");
            e.Line($"{e.Out(TemplateMatchNode.OutputPort)}, {e.Out(TemplateMatchNode.ScorePort)}, " +
                   $"{e.Out(TemplateMatchNode.BestPort)}, {e.Out(TemplateMatchNode.TablePort)} = " +
                   $"_template_match({e.In(TemplateMatchNode.ImagePort)}, {e.In(TemplateMatchNode.TemplatePort)}, " +
                   $"{Bool(n.Method == MatchMethod.SquaredDifference)}, {Float(n.Threshold)}, {Int(n.MaxMatches)})");
        });
        Register<YoloDetectorNode>((e, n) =>
        {
            if (Yolo(e, n.ModelPath, n.Classes, n.Confidence, n.Overlap, segment: false, ["detect", "segment"]) is { } call)
            {
                e.Line($"{e.Out(YoloDetectorNode.OutputPort)}, {e.Out(YoloDetectorNode.ObjectsPort)}, " +
                       $"{e.Out(YoloDetectorNode.CountPort)}, {e.Out(YoloDetectorNode.TablePort)} = {call}");
            }
        });
        Register<YoloSegmentationNode>((e, n) =>
        {
            if (Yolo(e, n.ModelPath, n.Classes, n.Confidence, n.Overlap, segment: true, ["segment"]) is { } call)
            {
                string objects = e.Out(YoloSegmentationNode.ObjectsPort);
                e.Line($"{e.Out(YoloSegmentationNode.OutputPort)}, {objects}, " +
                       $"{e.Out(YoloSegmentationNode.CountPort)}, {e.Out(YoloSegmentationNode.TablePort)} = {call}");
                Assign(e, YoloSegmentationNode.MaskPort, $"((({objects}) > 0).astype(np.uint8) * 255)");
            }
        });
        Register<YoloClassifierNode>((e, n) =>
        {
            if (Model(e, n.ModelPath, ["classify"]) is not { } info)
            {
                return;
            }
            int width = info.InputWidth > 0 ? info.InputWidth : OnnxModelInfo.DefaultClassifyInputSize;
            int height = info.InputHeight > 0 ? info.InputHeight : OnnxModelInfo.DefaultClassifyInputSize;
            e.Use("_yolo_classify");
            e.Line($"{e.Out(YoloClassifierNode.OutputPort)}, {e.Out(YoloClassifierNode.ClassPort)}, " +
                   $"{e.Out(YoloClassifierNode.ConfidencePort)}, {e.Out(YoloClassifierNode.TablePort)} = " +
                   $"_yolo_classify({e.In(YoloClassifierNode.ImagePort)}, {String(Path.GetFullPath(n.ModelPath!))}, " +
                   $"{Int(width)}, {Int(height)}, [{string.Join(", ", info.ClassNames.Select(String))}], {Int(YoloClassifierNode.TopClasses)})");
        });
    }

    /// <summary>
    /// The model file's description (input size, class names, task) - or null after e.Fail (no model, an unreadable
    /// file, a wrong task: the same errors as the node).
    /// </summary>
    private static OnnxModelInfo? Model(NodeEmitContext e, string? modelPath, string[] tasks)
    {
        if (string.IsNullOrWhiteSpace(modelPath))
        {
            e.Fail("No model selected: choose an .onnx file in Model.");
            return null;
        }
        try
        {
            OnnxModelInfo info = OnnxModelInfo.Read(modelPath);
            YoloDetectorNode.CheckTask(info, tasks);
            return info;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidDataException or InvalidOperationException)
        {
            e.Fail(ex.Message);
            return null;
        }
    }

    /// <summary>
    /// The call of the script's _yolo for a YOLO node - or null after e.Fail (no model, an unreadable file, a wrong task
    /// or class: the same errors as the node). What the model file says (input size, class names) is read now and
    /// written into the script: Python's OpenCV does not read it either, and this needs no onnx package there.
    /// </summary>
    private static string? Yolo(NodeEmitContext e, string? modelPath, string? classes, double confidence, double overlap,
        bool segment, string[] tasks)
    {
        if (Model(e, modelPath, tasks) is not { } info)
        {
            return null;
        }
        IReadOnlySet<int>? keep;
        try
        {
            keep = YoloDetectorNode.ParseClasses(classes, info);
        }
        catch (InvalidOperationException ex)
        {
            e.Fail(ex.Message);
            return null;
        }
        int width = info.InputWidth > 0 ? info.InputWidth : OnnxModelInfo.DefaultInputSize;
        int height = info.InputHeight > 0 ? info.InputHeight : OnnxModelInfo.DefaultInputSize;
        string keepText = keep is null ? "None" : "{" + string.Join(", ", keep.Order().Select(i => Int(i))) + "}";
        e.Use("_yolo");
        return $"_yolo({e.In(YoloDetectorNode.ImagePort)}, {String(Path.GetFullPath(modelPath!))}, {Int(width)}, {Int(height)}, " +
               $"[{string.Join(", ", info.ClassNames.Select(String))}], {Float(confidence)}, {Float(overlap)}, {keepText}, {Bool(segment)})";
    }

    // ---- geometry ----

    // ---- frequency domain ----

    private static void RegisterFrequency()
    {
        Register<SpectrumNode>((e, n) =>
        {
            e.Use("_frequency_spectrum");
            e.Line($"{e.Out(SpectrumNode.MagnitudePort)}, {e.Out(SpectrumNode.PhasePort)} = " +
                   $"_frequency_spectrum({e.In(SpectrumNode.InputPort)}, {Bool(n.Logarithmic)})");
        });

        Register<FrequencyFilterNode>((e, n) =>
        {
            if (!(n.Cutoff > 0) || !(n.Bandwidth > 0) || n.Order < 1)
            {
                e.Fail("Cutoff and Bandwidth must be greater than 0, Order at least 1.");
                return;
            }
            e.Use("_frequency_transfer");
            e.Use("_frequency_apply");
            e.Use("_convert_scale");
            string input = e.In(FrequencyFilterNode.InputPort);
            string transfer = e.Out(FrequencyFilterNode.TransferPort);
            // H first (float), the node's Filter output is its 8-bit picture.
            e.Line($"{transfer} = _frequency_transfer({input}.shape[0], {input}.shape[1], {String(n.Pass.ToString())}, " +
                   $"{String(n.Shape.ToString())}, {Float(n.Cutoff)}, {Float(n.Bandwidth)}, {Int(n.Order)})");
            e.Line($"{e.Out(FrequencyFilterNode.OutputPort)}, {e.Out(FrequencyFilterNode.SpectrumPort)} = " +
                   $"_frequency_apply({input}, {transfer}, {Bool(n.EffectiveScaling == ResultScaling.Stretch)})");
            e.Line($"{transfer} = _convert_scale({transfer}, 255)");
        });

        Register<NotchFilterNode>((e, n) =>
        {
            List<(int X, int Y)> points;
            try
            {
                points = PointListText.Parse(n.Points, "Points");
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            if (!(n.Radius > 0) || n.Order < 1)
            {
                e.Fail("Radius must be greater than 0, Order at least 1.");
                return;
            }
            e.Use("_frequency_notch");
            e.Use("_frequency_apply");
            string input = e.In(NotchFilterNode.InputPort);
            string notches = e.Out(NotchFilterNode.NotchesPort);
            e.Line($"{notches} = _frequency_notch({input}.shape[0], {input}.shape[1], " +
                   $"[{string.Join(", ", points.Select(p => $"({p.X}, {p.Y})"))}], {String(n.Shape.ToString())}, " +
                   $"{Float(n.Radius)}, {Int(n.Order)})");
            e.Line($"{e.Out(NotchFilterNode.OutputPort)}, {e.Out(NotchFilterNode.SpectrumPort)} = " +
                   $"_frequency_apply({input}, {notches}, False)");
            // The removed spots (less than half let through) as a mask.
            e.Line($"{notches} = cv2.threshold({notches}, 0.5, 255, cv2.THRESH_BINARY_INV)[1].astype(np.uint8)");
        });
    }

    private static void RegisterGeometry()
    {
        static string Resize(ResizeInterpolation mode) => mode switch
        {
            ResizeInterpolation.Nearest => "cv2.INTER_NEAREST",
            ResizeInterpolation.Linear => "cv2.INTER_LINEAR",
            ResizeInterpolation.Cubic => "cv2.INTER_CUBIC",
            ResizeInterpolation.Area => "cv2.INTER_AREA",
            _ => "cv2.INTER_LANCZOS4"
        };
        static string Warp(WarpInterpolation mode) => mode switch
        {
            WarpInterpolation.Nearest => "cv2.INTER_NEAREST",
            WarpInterpolation.Linear => "cv2.INTER_LINEAR",
            WarpInterpolation.Cubic => "cv2.INTER_CUBIC",
            _ => "cv2.INTER_LANCZOS4"
        };
        static (string Border, string Value) Fill(BorderFill fill) => fill switch
        {
            BorderFill.Black => ("cv2.BORDER_CONSTANT", "(0, 0, 0, 0)"),
            BorderFill.White => ("cv2.BORDER_CONSTANT", "(255, 255, 255, 255)"),
            BorderFill.Replicate => ("cv2.BORDER_REPLICATE", "(0, 0, 0, 0)"),
            BorderFill.Reflect => ("cv2.BORDER_REFLECT_101", "(0, 0, 0, 0)"),
            _ => ("cv2.BORDER_WRAP", "(0, 0, 0, 0)")
        };

        Register<CropNode>((e, n) =>
        {
            e.Use("_crop");
            Assign(e, CropNode.OutputPort, $"_crop({e.In(CropNode.InputPort)}, {Int(n.X)}, {Int(n.Y)}, {Int(n.Width)}, {Int(n.Height)})");
        });

        Register<ResizeNode>((e, n) =>
        {
            if (!(n.Scale > 0) || n.Width < 1 || n.Height < 1)
            {
                e.Fail("Scale, Width and Height must be greater than 0.");
                return;
            }
            e.Use("_resize");
            string mode = n.Mode switch { ResizeMode.Scale => "scale", ResizeMode.ExactSize => "exact", _ => "fit" };
            Assign(e, ResizeNode.OutputPort, $"_resize({e.In(ResizeNode.InputPort)}, \"{mode}\", {Float(n.Scale)}, " +
                                             $"{Int(n.Width)}, {Int(n.Height)}, {Resize(n.Interpolation)})");
        });

        Register<FlipNode>((e, n) =>
        {
            string input = e.In(FlipNode.InputPort);
            Assign(e, FlipNode.OutputPort, n.Operation switch
            {
                FlipOperation.FlipHorizontal => $"cv2.flip({input}, 1)",
                FlipOperation.FlipVertical => $"cv2.flip({input}, 0)",
                FlipOperation.Rotate90Clockwise => $"cv2.rotate({input}, cv2.ROTATE_90_CLOCKWISE)",
                FlipOperation.Rotate180 => $"cv2.rotate({input}, cv2.ROTATE_180)",
                FlipOperation.Rotate90CounterClockwise => $"cv2.rotate({input}, cv2.ROTATE_90_COUNTERCLOCKWISE)",
                _ => $"cv2.transpose({input})"
            });
        });

        Register<RotateNode>((e, n) =>
        {
            e.Use("_rotate");
            (string border, string value) = Fill(n.Background == BorderFill.Wrap ? BorderFill.Reflect : n.Background);
            Assign(e, RotateNode.OutputPort, $"_rotate({e.In(RotateNode.InputPort)}, {Float(n.Angle)}, {Bool(n.Enlarge)}, " +
                                             $"{Warp(n.Interpolation)}, {border}, {value})");
        });

        Register<PadNode>((e, n) =>
        {
            (string border, string value) = Fill(n.Fill);
            string input = e.In(PadNode.InputPort);
            if (n.Mode == PadMode.Margins)
            {
                (int top, int bottom, int left, int right) = n.Margins(0, 0); // margins do not depend on the size
                Assign(e, PadNode.OutputPort, $"cv2.copyMakeBorder({input}, {top}, {bottom}, {left}, {right}, {border}, value={value})");
                return;
            }
            e.Use("_pad");
            Assign(e, PadNode.OutputPort, $"_pad({input}, \"{(n.Mode == PadMode.Square ? "square" : "to_size")}\", " +
                                          $"({Int(n.Width)}, {Int(n.Height)}), {border}, {value})");
        });

        Register<PerspectiveNode>((e, n) =>
        {
            List<(int X, int Y)> picked;
            try
            {
                picked = PointListText.Parse(n.Corners, "Corners");
            }
            catch (FormatException ex)
            {
                e.Fail(ex.Message);
                return;
            }
            if (picked.Count != 4)
            {
                e.Fail($"Pick the 4 corners on the preview (Pick) - {picked.Count} given. Click the first, Shift + click the others.");
                return;
            }
            // Corners in order and the result's size depend on the corners only: computed here, as the app computes them.
            (int X, int Y)[] c = PerspectiveNode.Ordered(picked);
            (int width, int height) = n.TargetSize(c);
            e.Use("_keep_mask");
            string input = e.In(PerspectiveNode.InputPort), output = e.Out(PerspectiveNode.OutputPort);
            string matrix = e.Temp($"{output}_matrix");
            e.Line($"{matrix} = cv2.getPerspectiveTransform(");
            e.Line($"    np.float32([{string.Join(", ", c.Select(p => $"[{p.X}, {p.Y}]"))}]),  # top-left, top-right, bottom-right, bottom-left");
            e.Line($"    np.float32([[0, 0], [{width - 1}, 0], [{width - 1}, {height - 1}], [0, {height - 1}]]))");
            e.Line($"{output} = _keep_mask({input}, cv2.warpPerspective({input}, {matrix}, ({width}, {height}), " +
                   $"flags={Warp(n.Interpolation)}, borderMode=cv2.BORDER_CONSTANT, borderValue=0))");
        });
    }

    /// <summary>A 2-D array as a nested Python list: [[1, 2, 3], [4, 5, 6]].</summary>
    private static string Matrix<T>(T[,] values, Func<T, string> format) =>
        "[" + string.Join(", ", Enumerable.Range(0, values.GetLength(0)).Select(r =>
            "[" + string.Join(", ", Enumerable.Range(0, values.GetLength(1)).Select(c => format(values[r, c]))) + "]")) + "]";

    /// <summary>The cv2 constant of an OpenCvSharp colour conversion: BGR2HSV -> cv2.COLOR_BGR2HSV.</summary>
    private static string ColorCode(ColorConversionCodes code) => "cv2.COLOR_" + code; // cv2 keeps OpenCV's own spelling
}
