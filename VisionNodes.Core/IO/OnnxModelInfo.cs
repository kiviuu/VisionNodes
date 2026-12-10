using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace VisionNodes.Core.IO;

/// <summary>
/// What an ONNX file says about itself: the size of its input image and - for a model exported by Ultralytics -
/// its class names and task. OpenCV's DNN module runs a model but does not read these, so they are read here from
/// the file itself.
/// </summary>
/// <param name="InputWidth">The width the model takes (pixels); 0 = not fixed in the file.</param>
/// <param name="InputHeight">The height the model takes (pixels); 0 = not fixed in the file.</param>
/// <param name="ClassNames">Class names by index; empty when the file has none.</param>
/// <param name="Task">"detect", "segment", "classify"... (Ultralytics' metadata); null when not stated.</param>
public sealed record OnnxModelInfo(int InputWidth, int InputHeight, IReadOnlyList<string> ClassNames, string? Task,
    IReadOnlyDictionary<string, string> Metadata)
{
    /// <summary>The input size used when neither the file nor its metadata fix one (Ultralytics' default).</summary>
    public const int DefaultInputSize = 640;

    /// <summary>The same for a classification model (Ultralytics trains them at 224).</summary>
    public const int DefaultClassifyInputSize = 224;

    /// <summary>The name of class <paramref name="index"/>, or "class n" when the model has no name for it.</summary>
    public string ClassName(int index) => index >= 0 && index < ClassNames.Count ? ClassNames[index] : $"class {index}";

    public static OnnxModelInfo Read(string path) => Read(FileRetry.Run(() => File.ReadAllBytes(path)));

    /// <summary>
    /// Reads the parts of an ONNX file (a protobuf ModelProto) that are needed: the first graph input's shape and
    /// the metadata. Everything else - the weights are most of the file - is skipped without being decoded.
    /// </summary>
    /// <exception cref="InvalidDataException">Not an ONNX file (or a damaged one).</exception>
    public static OnnxModelInfo Read(ReadOnlySpan<byte> bytes)
    {
        var metadata = new Dictionary<string, string>(StringComparer.Ordinal);
        int width = 0, height = 0;
        bool sawGraph = false;
        var model = new ProtoReader(bytes);
        while (model.Next(out int field, out WireType wire))
        {
            if (field == 7 && wire == WireType.Bytes) // ModelProto.graph
            {
                sawGraph = true;
                (width, height) = InputSize(model.Bytes());
            }
            else if (field == 14 && wire == WireType.Bytes) // ModelProto.metadata_props
            {
                (string key, string value) = Entry(model.Bytes());
                metadata[key] = value;
            }
            else
            {
                model.Skip(wire);
            }
        }
        if (!sawGraph)
        {
            throw new InvalidDataException("This is not an ONNX model (no graph found).");
        }

        // A model with a free input size (dynamic export): the size it was trained for, from Ultralytics' metadata.
        if ((width <= 0 || height <= 0) && metadata.TryGetValue("imgsz", out string? imgsz) && ParseSize(imgsz) is { } trained)
        {
            (height, width) = trained;
        }
        IReadOnlyList<string> names = metadata.TryGetValue("names", out string? text) ? ParseNames(text) : [];
        return new OnnxModelInfo(width, height, names, metadata.GetValueOrDefault("task"), metadata);
    }

    /// <summary>GraphProto -> the first input's NCHW shape -> (W, H); 0 for a dimension that is not a number.</summary>
    private static (int Width, int Height) InputSize(ReadOnlySpan<byte> graph)
    {
        var reader = new ProtoReader(graph);
        while (reader.Next(out int field, out WireType wire))
        {
            if (field == 11 && wire == WireType.Bytes) // GraphProto.input (ValueInfoProto)
            {
                List<long> dims = Dims(reader.Bytes());
                // A dimension beyond any real input (or one that a cast to int would turn negative) counts as "not
                // fixed": the input blob is allocated from these numbers.
                static int Side(long value) => value is > 0 and <= MaxInputSize ? (int)value : 0;
                return dims.Count == 4 ? (Side(dims[3]), Side(dims[2])) : (0, 0);
            }
            reader.Skip(wire);
        }
        return (0, 0);
    }

    /// <summary>ValueInfoProto.type.tensor_type.shape.dim[*].dim_value (0 for a named / unknown dimension).</summary>
    private static List<long> Dims(ReadOnlySpan<byte> valueInfo)
    {
        var dims = new List<long>();
        ReadOnlySpan<byte> type = Child(valueInfo, 2);   // ValueInfoProto.type
        ReadOnlySpan<byte> tensor = Child(type, 1);      // TypeProto.tensor_type
        ReadOnlySpan<byte> shape = Child(tensor, 2);     // Tensor.shape
        var reader = new ProtoReader(shape);
        while (reader.Next(out int field, out WireType wire))
        {
            if (field == 1 && wire == WireType.Bytes) // TensorShapeProto.dim
            {
                long value = 0;
                var dim = new ProtoReader(reader.Bytes());
                while (dim.Next(out int dimField, out WireType dimWire))
                {
                    if (dimField == 1 && dimWire == WireType.Varint)
                    {
                        value = (long)dim.Varint();
                    }
                    else
                    {
                        dim.Skip(dimWire);
                    }
                }
                dims.Add(value);
            }
            else
            {
                reader.Skip(wire);
            }
        }
        return dims;
    }

    /// <summary>The first length-delimited field number <paramref name="number"/> of a message (empty if missing).</summary>
    private static ReadOnlySpan<byte> Child(ReadOnlySpan<byte> message, int number)
    {
        var reader = new ProtoReader(message);
        while (reader.Next(out int field, out WireType wire))
        {
            if (field == number && wire == WireType.Bytes)
            {
                return reader.Bytes();
            }
            reader.Skip(wire);
        }
        return [];
    }

    /// <summary>StringStringEntryProto: key = 1, value = 2.</summary>
    private static (string Key, string Value) Entry(ReadOnlySpan<byte> entry)
    {
        string key = "", value = "";
        var reader = new ProtoReader(entry);
        while (reader.Next(out int field, out WireType wire))
        {
            if (field is 1 or 2 && wire == WireType.Bytes)
            {
                string text = Encoding.UTF8.GetString(reader.Bytes());
                if (field == 1)
                {
                    key = text;
                }
                else
                {
                    value = text;
                }
            }
            else
            {
                reader.Skip(wire);
            }
        }
        return (key, value);
    }

    // Ultralytics writes the names as a Python dict: {0: 'fire', 1: 'smoke'} - quotes ' or ", with \ escapes.
    private static readonly Regex NameEntry = new(@"(\d+)\s*:\s*(?:'((?:[^'\\]|\\.)*)'|""((?:[^""\\]|\\.)*)"")", RegexOptions.Compiled);

    /// <summary>"{0: 'fire', 1: 'smoke'}" -> ["fire", "smoke"]; a missing index gets "class n".</summary>
    public static IReadOnlyList<string> ParseNames(string text)
    {
        var byIndex = new SortedDictionary<int, string>();
        foreach (Match match in NameEntry.Matches(text))
        {
            if (int.TryParse(match.Groups[1].Value, NumberStyles.None, CultureInfo.InvariantCulture, out int index) && index < 10_000)
            {
                string quoted = match.Groups[2].Success ? match.Groups[2].Value : match.Groups[3].Value;
                byIndex[index] = Unescape(quoted.Replace("\\'", "'"));
            }
        }
        if (byIndex.Count == 0)
        {
            return [];
        }
        var names = new string[byIndex.Keys.Max() + 1];
        for (int i = 0; i < names.Length; i++)
        {
            names[i] = byIndex.TryGetValue(i, out string? name) ? name : $"class {i}";
        }
        return names;
    }

    /// <summary>
    /// A name's Python escapes ("\\", "\n", "é"). The file may come from anywhere: an escape .NET does not know
    /// ("\q", a cut-off "\x") keeps the text as it is - Regex.Unescape would throw, and that is no "damaged file" error.
    /// </summary>
    private static string Unescape(string text)
    {
        try
        {
            return Regex.Unescape(text);
        }
        catch (ArgumentException)
        {
            return text;
        }
    }

    /// <summary>The largest input side taken from a file: anything bigger is a damaged (or hostile) value, not a model.</summary>
    private const int MaxInputSize = 16384;

    /// <summary>"[640, 640]" or "640" -> (height, width); null for anything else (also absurd sizes).</summary>
    private static (int Height, int Width)? ParseSize(string text)
    {
        // TryParse: "99999999999" in the metadata must not end in an OverflowException.
        int[] numbers = Regex.Matches(text, @"\d+")
            .Select(m => int.TryParse(m.Value, NumberStyles.None, CultureInfo.InvariantCulture, out int n) && n <= MaxInputSize ? n : 0)
            .ToArray();
        return numbers.Length switch
        {
            1 when numbers[0] > 0 => (numbers[0], numbers[0]),
            >= 2 when numbers[0] > 0 && numbers[1] > 0 => (numbers[0], numbers[1]),
            _ => null
        };
    }

    private enum WireType
    {
        Varint = 0,
        Fixed64 = 1,
        Bytes = 2,
        Fixed32 = 5
    }

    /// <summary>
    /// The smallest protobuf reader that walks a message field by field. No generated classes and no protobuf
    /// package: only a handful of fields are needed, and a damaged file must give a clear error, not a crash.
    /// </summary>
    private ref struct ProtoReader(ReadOnlySpan<byte> data)
    {
        private readonly ReadOnlySpan<byte> _data = data;
        private int _position;

        public bool Next(out int field, out WireType wire)
        {
            if (_position >= _data.Length)
            {
                field = 0;
                wire = default;
                return false;
            }
            ulong key = Varint();
            field = (int)(key >> 3);
            wire = (WireType)(key & 7);
            if (field <= 0 || wire is not (WireType.Varint or WireType.Fixed64 or WireType.Bytes or WireType.Fixed32))
            {
                throw Damaged();
            }
            return true;
        }

        public ulong Varint()
        {
            ulong value = 0;
            for (int shift = 0; shift < 64; shift += 7)
            {
                if (_position >= _data.Length)
                {
                    throw Damaged();
                }
                byte b = _data[_position++];
                value |= (ulong)(b & 0x7F) << shift;
                if ((b & 0x80) == 0)
                {
                    return value;
                }
            }
            throw Damaged();
        }

        public ReadOnlySpan<byte> Bytes()
        {
            ulong length = Varint();
            if (length > (ulong)(_data.Length - _position))
            {
                throw Damaged();
            }
            ReadOnlySpan<byte> bytes = _data.Slice(_position, (int)length);
            _position += (int)length;
            return bytes;
        }

        public void Skip(WireType wire)
        {
            switch (wire)
            {
                case WireType.Varint:
                    Varint();
                    break;
                case WireType.Fixed64:
                    Advance(8);
                    break;
                case WireType.Fixed32:
                    Advance(4);
                    break;
                default:
                    Bytes();
                    break;
            }
        }

        private void Advance(int count)
        {
            if (count > _data.Length - _position)
            {
                throw Damaged();
            }
            _position += count;
        }

        private static InvalidDataException Damaged() => new("This is not an ONNX model, or the file is damaged.");
    }
}
