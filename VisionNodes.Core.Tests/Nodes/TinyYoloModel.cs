using System.Text;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// A tiny but real ONNX model with the output of a YOLO detector - written byte by byte here, so the tests need no
/// download and no Python packages.
/// </summary>
/// <remarks>
/// The picture (S x S, RGB 0..1) is cut into G x G cells. Each cell is one "anchor": its box comes from a constant
/// (the cell's position), its class scores are the mean of a colour channel over the cell - class 0 = red,
/// class 1 = green, class 2 = blue. So a red square in a cell gives a class-0 object there with confidence 1.
/// Graph: Conv (the means; stride = cell) -> Add (the box constants) -> Reshape [1, C, G*G]
/// (-> Transpose [1, G*G, C] for the end-to-end layout).
/// </remarks>
internal static class TinyYoloModel
{
    /// <param name="size">The input size S (a multiple of <paramref name="grid"/>).</param>
    /// <param name="boxScale">Box size / cell size: 1 = the cell, 2 = twice as large (boxes of neighbours overlap).</param>
    /// <param name="endToEnd">[1, cells, 6] = x1, y1, x2, y2, score (red), class ((gx + gy) % classes) instead of [1, 4 + n, cells].</param>
    /// <param name="metadata">Ultralytics-style metadata (names, imgsz, task); null = the default for the classes.</param>
    /// <param name="masks">
    /// A segmentation model with this many mask prototypes (0 = detection): a second output [1, m, S/4, S/4] =
    /// mean of colour channel j over 4 x 4 pixels - 0.5, and every box's coefficients (20, 0, 0...). So an object's
    /// mask = the red pixels inside its box.
    /// </param>
    public static byte[] Create(int classes = 2, int size = 64, int grid = 2, double boxScale = 1, bool endToEnd = false,
        IReadOnlyDictionary<string, string>? metadata = null, bool dynamicInput = false, int masks = 0)
    {
        int cell = size / grid;
        int fixedChannels = endToEnd ? 6 : 4 + classes;
        int channels = fixedChannels + masks;

        // Conv weights [channels, 3, cell, cell]: a class channel averages its colour channel; the rest are 0.
        var weights = new float[channels * 3 * cell * cell];
        float mean = 1f / (cell * cell);
        for (int c = 0; c < channels; c++)
        {
            int colour = c >= fixedChannels ? -1 : endToEnd ? c == 4 ? 0 : -1 : c >= 4 ? c - 4 : -1;
            if (colour is >= 0 and < 3)
            {
                for (int i = 0; i < cell * cell; i++)
                {
                    weights[((c * 3) + colour) * cell * cell + i] = mean;
                }
            }
        }

        // The constants added per cell: the boxes (and in the end-to-end layout the class).
        var constants = new float[channels * grid * grid];
        double half = cell * boxScale / 2;
        for (int gy = 0; gy < grid; gy++)
        {
            for (int gx = 0; gx < grid; gx++)
            {
                double cx = (gx + 0.5) * cell, cy = (gy + 0.5) * cell;
                float[] values = endToEnd
                    ? [(float)(cx - half), (float)(cy - half), (float)(cx + half), (float)(cy + half), 0, (gx + gy) % classes]
                    : [(float)cx, (float)cy, (float)(2 * half), (float)(2 * half)];
                for (int c = 0; c < values.Length; c++)
                {
                    constants[(c * grid + gy) * grid + gx] = values[c];
                }
                for (int j = 0; j < masks; j++)
                {
                    constants[((fixedChannels + j) * grid + gy) * grid + gx] = j == 0 ? 20 : 0;
                }
            }
        }

        metadata ??= new Dictionary<string, string>
        {
            ["task"] = masks > 0 ? "segment" : "detect",
            ["imgsz"] = $"[{size}, {size}]",
            ["names"] = "{" + string.Join(", ", Enumerable.Range(0, classes).Select(i => $"{i}: '{new[] { "red", "green", "blue" }[i % 3]}'")) + "}"
        };

        var graph = new ProtoWriter();
        graph.Message(1, n => Node(n, "Conv", ["images", "W"], ["conv"],
            a => { Ints(a, "kernel_shape", cell, cell); }, a => { Ints(a, "strides", cell, cell); }));
        graph.Message(1, n => Node(n, "Add", ["conv", "P"], ["added"]));
        graph.Message(1, n => Node(n, "Reshape", ["added", "shape"], [endToEnd ? "flat" : "output0"]));
        if (endToEnd)
        {
            graph.Message(1, n => Node(n, "Transpose", ["flat"], ["output0"], a => { Ints(a, "perm", 0, 2, 1); }));
        }
        if (masks > 0)
        {
            graph.Message(1, n => Node(n, "Conv", ["images", "W2", "B2"], ["output1"],
                a => { Ints(a, "kernel_shape", 4, 4); }, a => { Ints(a, "strides", 4, 4); }));
        }
        graph.String(2, "tiny-yolo");
        graph.Message(5, t => FloatTensor(t, "W", [channels, 3, cell, cell], weights));
        graph.Message(5, t => FloatTensor(t, "P", [1, channels, grid, grid], constants));
        graph.Message(5, t => Int64Tensor(t, "shape", [1, channels, grid * grid]));
        if (masks > 0)
        {
            // Prototype j = mean of colour j (R, G, B) over 4 x 4 pixels, minus 0.5.
            var protoWeights = new float[masks * 3 * 16];
            for (int j = 0; j < masks; j++)
            {
                for (int i = 0; i < 16; i++)
                {
                    protoWeights[(j * 3 + j % 3) * 16 + i] = 1f / 16;
                }
            }
            graph.Message(5, t => FloatTensor(t, "W2", [masks, 3, 4, 4], protoWeights));
            graph.Message(5, t => FloatTensor(t, "B2", [masks], Enumerable.Repeat(-0.5f, masks).ToArray()));
        }
        graph.Message(11, v => ValueInfo(v, "images", dynamicInput ? [1, 3, 0, 0] : [1, 3, size, size]));
        graph.Message(12, v => ValueInfo(v, "output0", endToEnd ? [1, grid * grid, channels] : [1, channels, grid * grid]));
        if (masks > 0)
        {
            graph.Message(12, v => ValueInfo(v, "output1", [1, masks, size / 4, size / 4]));
        }

        return Model(graph, metadata);
    }

    /// <summary>The model written to a temporary file (one per setting, reused).</summary>
    public static string File(int classes = 2, int size = 64, int grid = 2, double boxScale = 1, bool endToEnd = false, int masks = 0)
    {
        string name = $"tiny-{classes}-{size}-{grid}-{boxScale.ToString(System.Globalization.CultureInfo.InvariantCulture)}" +
                      $"{(endToEnd ? "-e2e" : "")}{(masks > 0 ? $"-seg{masks}" : "")}.onnx";
        return Write(name, Create(classes, size, grid, boxScale, endToEnd, masks: masks));
    }

    /// <summary>
    /// A YOLO classification model: input S x S, class c = <paramref name="sharpness"/> x the mean of colour channel
    /// c % 3 (R, G, B) over the whole input, then softmax. A red picture -> "red" with ~0.98 (2 classes, sharpness 4).
    /// Graph: Conv (kernel = stride = S) -> Reshape [1, n] -> Softmax: the output [1, n] of Ultralytics' -cls models.
    /// </summary>
    public static byte[] CreateClassifier(int classes = 2, int size = 32, double sharpness = 4,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        var weights = new float[classes * 3 * size * size];
        float mean = (float)(sharpness / (size * size));
        for (int c = 0; c < classes; c++)
        {
            for (int i = 0; i < size * size; i++)
            {
                weights[((c * 3) + c % 3) * size * size + i] = mean;
            }
        }
        metadata ??= new Dictionary<string, string>
        {
            ["task"] = "classify",
            ["imgsz"] = $"[{size}, {size}]",
            ["names"] = "{" + string.Join(", ", Enumerable.Range(0, classes).Select(i => $"{i}: '{new[] { "red", "green", "blue" }[i % 3]}{(i >= 3 ? i : "")}'")) + "}"
        };

        var graph = new ProtoWriter();
        graph.Message(1, n => Node(n, "Conv", ["images", "W"], ["conv"],
            a => { Ints(a, "kernel_shape", size, size); }, a => { Ints(a, "strides", size, size); }));
        graph.Message(1, n => Node(n, "Reshape", ["conv", "shape"], ["flat"]));
        graph.Message(1, n => Node(n, "Softmax", ["flat"], ["output0"]));
        graph.String(2, "tiny-yolo-cls");
        graph.Message(5, t => FloatTensor(t, "W", [classes, 3, size, size], weights));
        graph.Message(5, t => Int64Tensor(t, "shape", [1, classes]));
        graph.Message(11, v => ValueInfo(v, "images", [1, 3, size, size]));
        graph.Message(12, v => ValueInfo(v, "output0", [1, classes]));
        return Model(graph, metadata);
    }

    /// <summary>The classification model written to a temporary file (one per setting, reused).</summary>
    public static string ClassifierFile(int classes = 2, int size = 32, double sharpness = 4)
    {
        string name = $"tiny-cls-{classes}-{size}-{sharpness.ToString(System.Globalization.CultureInfo.InvariantCulture)}.onnx";
        return Write(name, CreateClassifier(classes, size, sharpness));
    }

    private static string Write(string name, byte[] bytes)
    {
        string folder = Path.Combine(Path.GetTempPath(), "visionnodes-tests", "onnx");
        Directory.CreateDirectory(folder);
        string path = Path.Combine(folder, name);
        if (!System.IO.File.Exists(path) || !System.IO.File.ReadAllBytes(path).AsSpan().SequenceEqual(bytes))
        {
            System.IO.File.WriteAllBytes(path, bytes);
        }
        return path;
    }

    private static byte[] Model(ProtoWriter graph, IReadOnlyDictionary<string, string> metadata)
    {
        var model = new ProtoWriter();
        model.Varint(1, 7); // ir_version
        model.String(2, "VisionNodes tests");
        model.Message(7, g => g.Raw(graph));
        model.Message(8, o => { o.String(1, ""); o.Varint(2, 13); }); // opset 13
        foreach ((string key, string value) in metadata)
        {
            model.Message(14, e => { e.String(1, key); e.String(2, value); });
        }
        return model.ToArray();
    }

    private static void Node(ProtoWriter node, string op, string[] inputs, string[] outputs, params Action<ProtoWriter>[] attributes)
    {
        foreach (string input in inputs)
        {
            node.String(1, input);
        }
        foreach (string output in outputs)
        {
            node.String(2, output);
        }
        node.String(3, op + "_" + outputs[0]);
        node.String(4, op);
        foreach (Action<ProtoWriter> attribute in attributes)
        {
            node.Message(5, attribute);
        }
    }

    private static void Ints(ProtoWriter attribute, string name, params long[] values)
    {
        attribute.String(1, name);
        foreach (long value in values)
        {
            attribute.Varint(8, (ulong)value); // AttributeProto.ints
        }
        attribute.Varint(20, 7); // type = INTS
    }

    private static void FloatTensor(ProtoWriter tensor, string name, long[] dims, float[] values)
    {
        foreach (long dim in dims)
        {
            tensor.Varint(1, (ulong)dim);
        }
        tensor.Varint(2, 1); // FLOAT
        tensor.String(8, name);
        var raw = new byte[values.Length * 4];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length); // little-endian on every platform .NET runs on here
        tensor.Bytes(9, raw);
    }

    private static void Int64Tensor(ProtoWriter tensor, string name, long[] values)
    {
        tensor.Varint(1, (ulong)values.Length);
        tensor.Varint(2, 7); // INT64
        tensor.String(8, name);
        var raw = new byte[values.Length * 8];
        Buffer.BlockCopy(values, 0, raw, 0, raw.Length);
        tensor.Bytes(9, raw);
    }

    private static void ValueInfo(ProtoWriter value, string name, long[] dims)
    {
        value.String(1, name);
        value.Message(2, type => type.Message(1, tensor =>
        {
            tensor.Varint(1, 1); // FLOAT
            tensor.Message(2, shape =>
            {
                foreach (long dim in dims)
                {
                    shape.Message(1, d =>
                    {
                        if (dim > 0)
                        {
                            d.Varint(1, (ulong)dim);
                        }
                        else
                        {
                            d.String(2, "dynamic");
                        }
                    });
                }
            });
        }));
    }

    /// <summary>Protobuf encoding: a field key (number, wire type), then a varint or a length-prefixed block.</summary>
    private sealed class ProtoWriter
    {
        private readonly MemoryStream _stream = new();

        public void Varint(int field, ulong value)
        {
            WriteVarint(((ulong)field << 3) | 0);
            WriteVarint(value);
        }

        public void Bytes(int field, byte[] bytes)
        {
            WriteVarint(((ulong)field << 3) | 2);
            WriteVarint((ulong)bytes.Length);
            _stream.Write(bytes);
        }

        public void String(int field, string text) => Bytes(field, Encoding.UTF8.GetBytes(text));

        public void Message(int field, Action<ProtoWriter> write)
        {
            var inner = new ProtoWriter();
            write(inner);
            Bytes(field, inner.ToArray());
        }

        /// <summary>Copies another writer's fields into this one (a message body written separately).</summary>
        public void Raw(ProtoWriter other) => _stream.Write(other.ToArray());

        public byte[] ToArray() => _stream.ToArray();

        private void WriteVarint(ulong value)
        {
            while (value >= 0x80)
            {
                _stream.WriteByte((byte)(value | 0x80));
                value >>= 7;
            }
            _stream.WriteByte((byte)value);
        }
    }
}
