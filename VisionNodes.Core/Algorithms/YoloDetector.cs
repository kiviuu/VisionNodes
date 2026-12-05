using System.Runtime.InteropServices;
using OpenCvSharp;
using OpenCvSharp.Dnn;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Algorithms;

/// <summary>One object a model found: its class (0 = first), confidence (0..1) and box in image pixels.</summary>
/// <param name="Box">Rounded to whole pixels and clipped to the image; never empty.</param>
public sealed record DetectedObject(int Class, float Confidence, Rect Box)
{
    /// <summary>
    /// Segmentation models: the object's pixels inside <see cref="Box"/> (CV_8UC1, 0 / 255, the size of the box);
    /// null for detection. Owned by the <see cref="YoloResult"/> that holds the object.
    /// </summary>
    public Mat? Mask { get; init; }

    /// <summary>The object's pixel count: its mask's, or the box's without one.</summary>
    public int Area => Mask is null ? Box.Width * Box.Height : Cv2.CountNonZero(Mask);
}

/// <summary>What a model found in one picture; disposing frees the objects' masks.</summary>
public sealed class YoloResult(IReadOnlyList<DetectedObject> objects) : IDisposable
{
    public IReadOnlyList<DetectedObject> Objects { get; } = objects;

    public void Dispose()
    {
        foreach (DetectedObject o in Objects)
        {
            o.Mask?.Dispose();
        }
    }
}

/// <summary>
/// Runs a YOLO model (ONNX; Ultralytics YOLOv8 / YOLO11 and the end-to-end YOLOv10 / YOLO26 heads) with OpenCV's DNN
/// module: the picture is letterboxed to the model's input size, the raw output is decoded into boxes, overlapping
/// boxes of a class are merged (non-maximum suppression) - and for a segmentation model each object gets its mask.
/// </summary>
/// <remarks>
/// Every step is written so that the exported Python script (cv2.dnn + numpy) computes the same: the same OpenCV
/// calls, the arithmetic in double in the same order, rounding half to even (Math.Round = Python's round).
/// </remarks>
public static class YoloDetector
{
    /// <summary>At most this many objects per picture (Ultralytics' max_det).</summary>
    public const int MaxDetections = 300;

    /// <summary>The grey of the letterbox borders (Ultralytics trains with it).</summary>
    public const double PadValue = 114;

    /// <summary>Boxes only (a segmentation model's masks are not computed).</summary>
    /// <param name="keep">The classes to report; null = all.</param>
    public static IReadOnlyList<DetectedObject> Detect(Net net, OnnxModelInfo info, Mat image, double confidence, double overlap,
        IReadOnlySet<int>? keep) =>
        Run(net, info, image, confidence, overlap, keep, masks: false).Objects;

    /// <summary>Boxes and masks: the model must be a segmentation model (its second output: the mask prototypes).</summary>
    public static YoloResult Segment(Net net, OnnxModelInfo info, Mat image, double confidence, double overlap,
        IReadOnlySet<int>? keep) =>
        Run(net, info, image, confidence, overlap, keep, masks: true);

    private static YoloResult Run(Net net, OnnxModelInfo info, Mat image, double confidence, double overlap,
        IReadOnlySet<int>? keep, bool masks)
    {
        int inputWidth = info.InputWidth > 0 ? info.InputWidth : OnnxModelInfo.DefaultInputSize;
        int inputHeight = info.InputHeight > 0 ? info.InputHeight : OnnxModelInfo.DefaultInputSize;
        var letterbox = Letterbox.For(image.Width, image.Height, inputWidth, inputHeight);

        using Mat padded = letterbox.Apply(image);
        // 0..255 BGR -> 0..1 RGB, NCHW: what Ultralytics models take.
        using Mat blob = CvDnn.BlobFromImage(padded, 1 / 255.0, new Size(), new Scalar(), swapRB: true, crop: false);
        net.SetInput(blob);
        // All outputs: a detection model has one ([1, 4 + n, boxes]), a segmentation model a second one with the
        // mask prototypes ([1, 32, 160, 160]).
        string[] names = net.GetUnconnectedOutLayersNames().Select(n => n ?? "").ToArray();
        Mat[] outputs = names.Select(_ => new Mat()).ToArray();
        try
        {
            net.Forward(outputs, names);
            Mat? output = outputs.FirstOrDefault(o => o.Dims == 3);
            Mat? protoMat = outputs.FirstOrDefault(o => o.Dims == 4);
            if (output is null || output.Size(0) != 1)
            {
                throw new InvalidOperationException(
                    $"The model's output has the shape {string.Join(" + ", outputs.Select(Shape))}; a YOLO model gives " +
                    "[1, 4 + classes, boxes] or [1, boxes, 6] (and the mask prototypes [1, 32, h, w] for segmentation).");
            }
            if (masks && protoMat is null)
            {
                throw new InvalidOperationException("This model gives no masks (no mask prototypes among its outputs): it is a detection model - use the YOLO detector.");
            }
            int coefficients = protoMat?.Size(1) ?? 0;
            int rows = output.Size(1), columns = output.Size(2);
            float[] data = Floats(output);

            List<Candidate> candidates = IsEndToEnd(rows, columns, coefficients)
                ? EndToEnd(data, rows, columns, coefficients, letterbox, image.Size(), confidence, keep)
                : Suppress(Grid(data, rows, columns, coefficients, letterbox, image.Size(), confidence, keep), overlap);
            List<Candidate> found = candidates
                .OrderByDescending(c => c.Confidence).ThenBy(c => c.Class).ThenBy(c => c.Index)
                .Take(MaxDetections)
                .ToList();

            if (!masks)
            {
                return new YoloResult(found.Select(c => new DetectedObject(c.Class, c.Confidence, c.Box)).ToList());
            }
            var prototypes = new Prototypes(Floats(protoMat!), coefficients, protoMat!.Size(2), protoMat.Size(3), inputWidth, inputHeight);
            return new YoloResult(found.Select(c => new DetectedObject(c.Class, c.Confidence, c.Box)
            {
                Mask = prototypes.Mask(c.Coefficients, c.Box, letterbox, image.Size())
            }).ToList());
        }
        finally
        {
            foreach (Mat o in outputs)
            {
                o.Dispose();
            }
        }
    }

    private static float[] Floats(Mat mat)
    {
        var data = new float[mat.Total()];
        using Mat? copy = mat.IsContinuous() ? null : mat.Clone(); // one block to copy from
        Marshal.Copy((copy ?? mat).Data, data, 0, data.Length);
        return data;
    }

    /// <summary>
    /// [1, boxes, 6 (+ m)] = (x1, y1, x2, y2, score, class (, mask coefficients)) per row: the NMS-free heads (YOLOv10,
    /// YOLO26). [1, 4 + n (+ m), boxes] otherwise. A model with 2 classes gives [1, 6, 8400] - the order of the sizes
    /// tells them apart.
    /// </summary>
    private static bool IsEndToEnd(int rows, int columns, int coefficients) => columns == 6 + coefficients && rows > columns;

    private static string Shape(Mat mat) =>
        "[" + string.Join(", ", Enumerable.Range(0, mat.Dims).Select(mat.Size)) + "]";

    private sealed record Candidate(int Index, int Class, float Confidence, double X1, double Y1, double X2, double Y2, Rect Box,
        float[] Coefficients);

    /// <summary>[1, 4 + n + m, boxes]: per box the centre, size (input pixels), one score per class, m mask coefficients.</summary>
    private static List<Candidate> Grid(float[] data, int rows, int count, int coefficients, Letterbox letterbox, Size image,
        double confidence, IReadOnlySet<int>? keep)
    {
        int classes = rows - 4 - coefficients;
        if (classes < 1)
        {
            throw new InvalidOperationException($"The model's output has {rows} rows per box; a detection model has 4 + one per class.");
        }
        var candidates = new List<Candidate>();
        for (int i = 0; i < count; i++)
        {
            // The best class (the first one on a tie - like numpy's argmax).
            int best = 0;
            float score = data[4 * count + i];
            for (int c = 1; c < classes; c++)
            {
                float s = data[(4 + c) * count + i];
                if (s > score)
                {
                    score = s;
                    best = c;
                }
            }
            if (score < confidence || keep is not null && !keep.Contains(best))
            {
                continue;
            }
            var mask = new float[coefficients];
            for (int j = 0; j < coefficients; j++)
            {
                mask[j] = data[(4 + classes + j) * count + i];
            }
            double cx = data[i], cy = data[count + i], w = data[2 * count + i], h = data[3 * count + i];
            Add(candidates, i, best, score, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, mask, letterbox, image);
        }
        return candidates;
    }

    /// <summary>[1, boxes, 6 + m]: corners (input pixels), score, class, mask coefficients - already without overlaps.</summary>
    private static List<Candidate> EndToEnd(float[] data, int count, int columns, int coefficients, Letterbox letterbox, Size image,
        double confidence, IReadOnlySet<int>? keep)
    {
        var candidates = new List<Candidate>();
        for (int i = 0; i < count; i++)
        {
            int row = i * columns;
            float score = data[row + 4];
            int cls = (int)data[row + 5];
            if (score < confidence || keep is not null && !keep.Contains(cls))
            {
                continue;
            }
            float[] mask = data.AsSpan(row + 6, coefficients).ToArray();
            Add(candidates, i, cls, score, data[row], data[row + 1], data[row + 2], data[row + 3], mask, letterbox, image);
        }
        return candidates;
    }

    /// <summary>A box in input pixels -> image pixels (undo the letterbox), clipped, rounded; empty boxes are dropped.</summary>
    private static void Add(List<Candidate> candidates, int index, int cls, float score, double x1, double y1, double x2, double y2,
        float[] coefficients, Letterbox letterbox, Size image)
    {
        x1 = Math.Clamp((x1 - letterbox.Left) / letterbox.Scale, 0, image.Width);
        y1 = Math.Clamp((y1 - letterbox.Top) / letterbox.Scale, 0, image.Height);
        x2 = Math.Clamp((x2 - letterbox.Left) / letterbox.Scale, 0, image.Width);
        y2 = Math.Clamp((y2 - letterbox.Top) / letterbox.Scale, 0, image.Height);
        int left = (int)Math.Round(x1), top = (int)Math.Round(y1), right = (int)Math.Round(x2), bottom = (int)Math.Round(y2);
        if (right > left && bottom > top)
        {
            candidates.Add(new Candidate(index, cls, score, x1, y1, x2, y2, new Rect(left, top, right - left, bottom - top), coefficients));
        }
    }

    /// <summary>
    /// Non-maximum suppression class by class: of boxes of one class that overlap more than <paramref name="overlap"/>
    /// (intersection over union) only the most confident stays. OpenCV's NMSBoxes, on the unrounded boxes.
    /// </summary>
    private static List<Candidate> Suppress(List<Candidate> candidates, double overlap)
    {
        var kept = new List<Candidate>();
        foreach (IGrouping<int, Candidate> group in candidates.GroupBy(c => c.Class).OrderBy(g => g.Key))
        {
            List<Candidate> members = group.ToList();
            CvDnn.NMSBoxes(members.Select(c => new Rect2d(c.X1, c.Y1, c.X2 - c.X1, c.Y2 - c.Y1)),
                members.Select(c => c.Confidence), 0f, (float)overlap, out int[] indices);
            kept.AddRange(indices.Select(i => members[i]));
        }
        return kept;
    }

    /// <summary>
    /// A segmentation model's mask prototypes: m small pictures (e.g. 32 of 160 x 160, a quarter of the input). An
    /// object's mask is the sum of the prototypes weighted by its m coefficients - positive = the object.
    /// </summary>
    private sealed class Prototypes(float[] data, int count, int height, int width, int inputWidth, int inputHeight)
    {
        /// <summary>
        /// The object's mask inside its box (box-sized, 0 / 255). Only the part of the prototypes under the box is
        /// summed (in double, prototype by prototype - the script sums in the same order), then scaled to the
        /// box's pixels with OpenCV's bilinear warpAffine. That undoes the letterbox in one step: an image pixel's
        /// centre maps to its place in the model's input, and from there to the prototypes' quarter size.
        /// </summary>
        public Mat Mask(float[] coefficients, Rect box, Letterbox letterbox, Size image)
        {
            double rx = (double)width / inputWidth, ry = (double)height / inputHeight;
            double sx = (double)letterbox.Width / image.Width, sy = (double)letterbox.Height / image.Height;
            // Prototype coordinate of the box's pixel (x, y): u = a x + b, v = c y + d.
            double a = sx * rx, b = ((box.X + 0.5) * sx + letterbox.Left) * rx - 0.5;
            double c = sy * ry, d = ((box.Y + 0.5) * sy + letterbox.Top) * ry - 0.5;
            // The prototypes' part the box samples, one pixel more around for the interpolation.
            int u0 = Math.Clamp((int)Math.Floor(b) - 1, 0, width - 1);
            int u1 = Math.Clamp((int)Math.Ceiling(a * (box.Width - 1) + b) + 2, u0 + 1, width);
            int v0 = Math.Clamp((int)Math.Floor(d) - 1, 0, height - 1);
            int v1 = Math.Clamp((int)Math.Ceiling(c * (box.Height - 1) + d) + 2, v0 + 1, height);
            int partWidth = u1 - u0, partHeight = v1 - v0;

            var logits = new double[partWidth * partHeight];
            for (int j = 0; j < count; j++)
            {
                double weight = coefficients[j];
                int plane = j * width * height;
                for (int v = 0; v < partHeight; v++)
                {
                    int source = plane + (v0 + v) * width + u0, target = v * partWidth;
                    for (int u = 0; u < partWidth; u++)
                    {
                        logits[target + u] += weight * data[source + u];
                    }
                }
            }

            using var part = Mat.FromPixelData(partHeight, partWidth, MatType.CV_64FC1, logits);
            using var transform = Mat.FromPixelData(2, 3, MatType.CV_64FC1, new[] { a, 0, b - u0, 0, c, d - v0 });
            using var scaled = new Mat();
            Cv2.WarpAffine(part, scaled, transform, box.Size, InterpolationFlags.Linear | InterpolationFlags.WarpInverseMap,
                BorderTypes.Replicate);
            var mask = new Mat();
            Cv2.Compare(scaled, Scalar.All(0), mask, CmpTypes.GT);
            return mask;
        }
    }

    /// <summary>
    /// Fitting a picture into the model's input without distorting it: scaled to fit, the rest filled with grey,
    /// the picture in the middle - exactly as Ultralytics does (its LetterBox, including the 0.1 rounding nudge).
    /// </summary>
    public readonly record struct Letterbox(double Scale, int Width, int Height, int Left, int Top, int Right, int Bottom)
    {
        public static Letterbox For(int imageWidth, int imageHeight, int inputWidth, int inputHeight)
        {
            double scale = Math.Min((double)inputHeight / imageHeight, (double)inputWidth / imageWidth);
            int width = (int)Math.Round(imageWidth * scale), height = (int)Math.Round(imageHeight * scale);
            double dw = (inputWidth - width) / 2.0, dh = (inputHeight - height) / 2.0;
            return new Letterbox(scale, width, height,
                (int)Math.Round(dw - 0.1), (int)Math.Round(dh - 0.1), (int)Math.Round(dw + 0.1), (int)Math.Round(dh + 0.1));
        }

        /// <summary>The padded BGR picture, the model's input size (a new Mat).</summary>
        public Mat Apply(Mat image)
        {
            Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
            using (converted)
            {
                using var resized = new Mat();
                if (bgr.Width != Width || bgr.Height != Height)
                {
                    Cv2.Resize(bgr, resized, new Size(Width, Height), interpolation: InterpolationFlags.Linear);
                }
                else
                {
                    bgr.CopyTo(resized);
                }
                var padded = new Mat();
                Cv2.CopyMakeBorder(resized, padded, Top, Bottom, Left, Right, BorderTypes.Constant, Scalar.All(PadValue));
                return padded;
            }
        }
    }

    /// <summary>
    /// The picture with every found object: its box and "name 87%" above it, its pixels tinted when it has a mask,
    /// one colour per class (the colours of the Dataset node's preview, so a model and its training data look alike).
    /// </summary>
    public static void Draw(Mat image, IReadOnlyList<DetectedObject> detections, OnnxModelInfo info, Mat result)
    {
        Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
        using (converted)
        {
            bgr.CopyTo(result);
        }
        int thickness = Math.Max(1, Math.Min(result.Width, result.Height) / 250);
        double fontScale = 0.4 * thickness;
        int textThickness = Math.Max(1, thickness / 2);
        // The least confident first: where boxes overlap, the most confident is drawn last, on top.
        for (int i = detections.Count - 1; i >= 0; i--)
        {
            DetectedObject d = detections[i];
            Scalar colour = Annotations.ClassColours[d.Class % Annotations.ClassColours.Length];
            if (d.Mask is { } mask)
            {
                Tint(result, d.Box, mask, colour);
            }
            Cv2.Rectangle(result, d.Box, colour, thickness);
            int y = d.Box.Y >= 12 * thickness ? d.Box.Y - 3 * thickness : d.Box.Y + d.Box.Height + 11 * thickness;
            Cv2.PutText(result, $"{info.ClassName(d.Class)} {Percent(d.Confidence)}%", new Point(d.Box.X, y),
                HersheyFonts.HersheySimplex, fontScale, colour, textThickness);
        }
    }

    /// <summary>0.874 -> 87. Rounded by hand (half up) - number formatting rounds differently in .NET and Python.</summary>
    public static int Percent(float confidence) => (int)Math.Floor(confidence * 100.0 + 0.5);

    /// <summary>
    /// The objects as a label map: object i gets label i + 1 (1 = the most confident) - its box, or its mask's
    /// pixels. Painted from the least confident, so where objects overlap the more confident one keeps the pixels.
    /// </summary>
    public static void Labels(Size size, IReadOnlyList<DetectedObject> detections, Mat labels)
    {
        labels.Create(size, MatType.CV_32SC1);
        labels.SetTo(Scalar.All(0));
        for (int i = detections.Count - 1; i >= 0; i--)
        {
            using Mat box = new Mat(labels, detections[i].Box);
            box.SetTo(Scalar.All(i + 1), detections[i].Mask); // a segmentation model: only the object's own pixels
        }
    }

    /// <summary>
    /// The object's pixels half way to its class colour: (pixel + colour + 1) / 2 in whole numbers - the same in the
    /// script, where a floating-point blend could round differently.
    /// </summary>
    private static void Tint(Mat image, Rect box, Mat mask, Scalar colour)
    {
        using Mat part = new Mat(image, box); // a view into the image: its rows are not one block, hence row by row
        var pixels = part.AsRows<Vec3b>();
        var inside = mask.AsRows<byte>();
        int b = (int)colour.Val0, g = (int)colour.Val1, r = (int)colour.Val2;
        for (int y = 0; y < box.Height; y++)
        {
            Span<Vec3b> row = pixels[y];
            ReadOnlySpan<byte> rowInside = inside[y];
            for (int x = 0; x < box.Width; x++)
            {
                if (rowInside[x] != 0)
                {
                    Vec3b p = row[x];
                    row[x] = new Vec3b((byte)((p.Item0 + b + 1) >> 1), (byte)((p.Item1 + g + 1) >> 1), (byte)((p.Item2 + r + 1) >> 1));
                }
            }
        }
    }
}
