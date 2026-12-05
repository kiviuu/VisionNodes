using OpenCvSharp;
using OpenCvSharp.Dnn;
using VisionNodes.Core.IO;

namespace VisionNodes.Core.Algorithms;

/// <summary>One class of a classification and how likely the picture belongs to it (0..1).</summary>
public readonly record struct ClassScore(int Class, float Probability);

/// <summary>
/// Runs a YOLO classification model (ONNX; Ultralytics YOLOv8-cls / YOLO11-cls) with OpenCV's DNN module: the picture
/// is scaled to cover the model's input and its middle is cut out (as Ultralytics' classify_transforms), the model
/// gives one probability per class.
/// </summary>
/// <remarks>
/// Written so that the exported Python script computes the same: the same OpenCV calls, the sizes from the same
/// double arithmetic, rounding half to even (Math.Round = Python's round). Ultralytics itself resizes with PIL
/// (antialiased): INTER_AREA when shrinking is the OpenCV filter closest to it, so the probabilities are very near
/// but not bit for bit Ultralytics' own.
/// </remarks>
public static class YoloClassifier
{
    /// <summary>All classes, the most likely first (ties: the lower class number first).</summary>
    public static IReadOnlyList<ClassScore> Classify(Net net, OnnxModelInfo info, Mat image)
    {
        int inputWidth = info.InputWidth > 0 ? info.InputWidth : OnnxModelInfo.DefaultClassifyInputSize;
        int inputHeight = info.InputHeight > 0 ? info.InputHeight : OnnxModelInfo.DefaultClassifyInputSize;

        using Mat crop = CenterCrop(image, inputWidth, inputHeight);
        // 0..255 BGR -> 0..1 RGB, NCHW: what Ultralytics models take (classification: no mean / std).
        using Mat blob = CvDnn.BlobFromImage(crop, 1 / 255.0, new Size(), new Scalar(), swapRB: true, crop: false);
        net.SetInput(blob);
        using Mat output = net.Forward();
        if (output.Dims != 2 || output.Size(0) != 1)
        {
            string shape = "[" + string.Join(", ", Enumerable.Range(0, output.Dims).Select(output.Size)) + "]";
            throw new InvalidOperationException(
                $"The model's output has the shape {shape}; a YOLO classification model gives [1, classes]. " +
                "For a detection or segmentation model use the YOLO detector or YOLO segmentation.");
        }
        int classes = output.Size(1);
        var scores = new ClassScore[classes];
        for (int i = 0; i < classes; i++)
        {
            scores[i] = new ClassScore(i, output.At<float>(0, i));
        }
        // The probabilities as Ultralytics' Classify head gives them (softmax inside the exported model).
        return scores.OrderByDescending(s => s.Probability).ThenBy(s => s.Class).ToList();
    }

    /// <summary>
    /// The picture scaled so it covers width x height without distortion, then its middle of that size (a new BGR
    /// Mat). A square input: the shorter side becomes the input size - torchvision's Resize(size) + CenterCrop(size).
    /// </summary>
    public static Mat CenterCrop(Mat image, int width, int height)
    {
        Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
        using (converted)
        {
            int w = bgr.Width, h = bgr.Height;
            int scaledWidth, scaledHeight;
            // Which side limits: the one that must be scaled the most to reach the input. int() like Python's.
            if ((long)w * height <= (long)h * width)
            {
                scaledWidth = width;
                scaledHeight = Math.Max(height, (int)((double)width * h / w));
            }
            else
            {
                scaledHeight = height;
                scaledWidth = Math.Max(width, (int)((double)height * w / h));
            }
            using var resized = new Mat();
            if (scaledWidth != w || scaledHeight != h)
            {
                // Shrinking: INTER_AREA (averages, no aliasing - near PIL's antialiased bilinear); enlarging: bilinear.
                bool shrink = scaledWidth < w || scaledHeight < h;
                Cv2.Resize(bgr, resized, new Size(scaledWidth, scaledHeight),
                    interpolation: shrink ? InterpolationFlags.Area : InterpolationFlags.Linear);
            }
            else
            {
                bgr.CopyTo(resized);
            }
            int left = (int)Math.Round((scaledWidth - width) / 2.0), top = (int)Math.Round((scaledHeight - height) / 2.0);
            using var middle = new Mat(resized, new Rect(left, top, width, height));
            return middle.Clone();
        }
    }

    /// <summary>The picture with "name 92%" in its top left corner (white with a black edge).</summary>
    public static void Draw(Mat image, ClassScore best, OnnxModelInfo info, Mat result)
    {
        Mat bgr = InputMatching.WithChannels(image, 3, out Mat? converted);
        using (converted)
        {
            bgr.CopyTo(result);
        }
        Annotations.Caption(result, $"{info.ClassName(best.Class)} {YoloDetector.Percent(best.Probability)}%");
    }
}
