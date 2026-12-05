using System.Runtime.InteropServices;
using OpenCvSharp;
using OpenCvSharp.Dnn;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Algorithms;

/// <summary>One object a model found: its class (0 = first), confidence (0..1) and box in image pixels.</summary>
/// <param name="Box">Rounded to whole pixels and clipped to the image; never empty.</param>
public sealed record DetectedObject(int Class, float Confidence, Rect Box);

/// <summary>
/// Runs a YOLO detection model (ONNX, Ultralytics YOLOv8 / YOLO11 and the end-to-end YOLOv10 / YOLO26 heads) with
/// OpenCV's DNN module: the picture is letterboxed to the model's input size, the raw output is decoded into boxes,
/// overlapping boxes of a class are merged (non-maximum suppression).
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

    /// <param name="keep">The classes to report; null = all.</param>
    public static IReadOnlyList<DetectedObject> Detect(Net net, OnnxModelInfo info, Mat image, double confidence, double overlap,
        IReadOnlySet<int>? keep)
    {
        int inputWidth = info.InputWidth > 0 ? info.InputWidth : OnnxModelInfo.DefaultInputSize;
        int inputHeight = info.InputHeight > 0 ? info.InputHeight : OnnxModelInfo.DefaultInputSize;
        var letterbox = Letterbox.For(image.Width, image.Height, inputWidth, inputHeight);

        using Mat padded = letterbox.Apply(image);
        // 0..255 BGR -> 0..1 RGB, NCHW: what Ultralytics models take.
        using Mat blob = CvDnn.BlobFromImage(padded, 1 / 255.0, new Size(), new Scalar(), swapRB: true, crop: false);
        net.SetInput(blob);
        using Mat output = net.Forward();
        if (output.Dims != 3 || output.Size(0) != 1)
        {
            throw new InvalidOperationException(
                $"The model's output has the shape {Shape(output)}; a YOLO detection model gives [1, 4 + classes, boxes] or [1, boxes, 6].");
        }

        int rows = output.Size(1), columns = output.Size(2);
        var data = new float[rows * columns];
        using (Mat continuous = output.IsContinuous() ? output : output.Clone())
        {
            Marshal.Copy(continuous.Data, data, 0, data.Length);
        }

        List<Candidate> candidates = IsEndToEnd(rows, columns)
            ? EndToEnd(data, rows, letterbox, image.Size(), confidence, keep)
            : Suppress(Grid(data, rows, columns, letterbox, image.Size(), confidence, keep), overlap);

        return candidates
            .OrderByDescending(c => c.Confidence).ThenBy(c => c.Class).ThenBy(c => c.Index)
            .Take(MaxDetections)
            .Select(c => new DetectedObject(c.Class, c.Confidence, c.Box))
            .ToList();
    }

    /// <summary>
    /// [1, boxes, 6] = (x1, y1, x2, y2, score, class) per row: the NMS-free heads (YOLOv10, YOLO26). [1, 4 + n, boxes]
    /// otherwise. A model with 2 classes gives [1, 6, 8400] - the order of the sizes tells them apart.
    /// </summary>
    private static bool IsEndToEnd(int rows, int columns) => columns == 6 && rows > 6;

    private static string Shape(Mat mat) =>
        "[" + string.Join(", ", Enumerable.Range(0, mat.Dims).Select(mat.Size)) + "]";

    private sealed record Candidate(int Index, int Class, float Confidence, double X1, double Y1, double X2, double Y2, Rect Box);

    /// <summary>[1, 4 + n, boxes]: per box the centre, size (input pixels) and one score per class.</summary>
    private static List<Candidate> Grid(float[] data, int rows, int count, Letterbox letterbox, Size image, double confidence,
        IReadOnlySet<int>? keep)
    {
        int classes = rows - 4;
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
            double cx = data[i], cy = data[count + i], w = data[2 * count + i], h = data[3 * count + i];
            Add(candidates, i, best, score, cx - w / 2, cy - h / 2, cx + w / 2, cy + h / 2, letterbox, image);
        }
        return candidates;
    }

    /// <summary>[1, boxes, 6]: corners (input pixels), score, class - already without overlaps.</summary>
    private static List<Candidate> EndToEnd(float[] data, int count, Letterbox letterbox, Size image, double confidence,
        IReadOnlySet<int>? keep)
    {
        var candidates = new List<Candidate>();
        for (int i = 0; i < count; i++)
        {
            float score = data[i * 6 + 4];
            int cls = (int)data[i * 6 + 5];
            if (score < confidence || keep is not null && !keep.Contains(cls))
            {
                continue;
            }
            Add(candidates, i, cls, score, data[i * 6], data[i * 6 + 1], data[i * 6 + 2], data[i * 6 + 3], letterbox, image);
        }
        return candidates;
    }

    /// <summary>A box in input pixels -> image pixels (undo the letterbox), clipped, rounded; empty boxes are dropped.</summary>
    private static void Add(List<Candidate> candidates, int index, int cls, float score, double x1, double y1, double x2, double y2,
        Letterbox letterbox, Size image)
    {
        x1 = Math.Clamp((x1 - letterbox.Left) / letterbox.Scale, 0, image.Width);
        y1 = Math.Clamp((y1 - letterbox.Top) / letterbox.Scale, 0, image.Height);
        x2 = Math.Clamp((x2 - letterbox.Left) / letterbox.Scale, 0, image.Width);
        y2 = Math.Clamp((y2 - letterbox.Top) / letterbox.Scale, 0, image.Height);
        int left = (int)Math.Round(x1), top = (int)Math.Round(y1), right = (int)Math.Round(x2), bottom = (int)Math.Round(y2);
        if (right > left && bottom > top)
        {
            candidates.Add(new Candidate(index, cls, score, x1, y1, x2, y2, new Rect(left, top, right - left, bottom - top)));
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
    /// The picture with every found object: its box and "name 87%" above it, one colour per class (the colours of
    /// the Dataset node's preview, so a model and its training data look alike).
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
            Cv2.Rectangle(result, d.Box, colour, thickness);
            int y = d.Box.Y >= 12 * thickness ? d.Box.Y - 3 * thickness : d.Box.Y + d.Box.Height + 11 * thickness;
            Cv2.PutText(result, $"{info.ClassName(d.Class)} {Percent(d.Confidence)}%", new Point(d.Box.X, y),
                HersheyFonts.HersheySimplex, fontScale, colour, textThickness);
        }
    }

    /// <summary>0.874 -> 87. Rounded by hand (half up) - number formatting rounds differently in .NET and Python.</summary>
    public static int Percent(float confidence) => (int)Math.Floor(confidence * 100.0 + 0.5);

    /// <summary>
    /// The objects as a label map: box i gets label i + 1 (1 = the most confident). Painted from the least
    /// confident, so where boxes overlap the more confident object keeps the pixels.
    /// </summary>
    public static void Labels(Size size, IReadOnlyList<DetectedObject> detections, Mat labels)
    {
        labels.Create(size, MatType.CV_32SC1);
        labels.SetTo(Scalar.All(0));
        for (int i = detections.Count - 1; i >= 0; i--)
        {
            using Mat box = new Mat(labels, detections[i].Box);
            box.SetTo(Scalar.All(i + 1));
        }
    }
}
