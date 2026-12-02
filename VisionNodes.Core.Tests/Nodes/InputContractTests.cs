using OpenCvSharp;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;
using VisionNodes.Core.Registry;

namespace VisionNodes.Core.Tests.Nodes;

/// <summary>
/// Contract for EVERY node: it must never write into its input images. An input Mat is the upstream node's
/// cached result - shared with every other node reading it, and since branches run in parallel, possibly read
/// by another thread at that very moment. A node that changed it would corrupt the cache (wrong results after
/// the next change) and, in parallel, race with its neighbours.
/// </summary>
public class InputContractTests
{
    /// <summary>Hands out a fixed value of one port type (a fresh copy per evaluation: the cache owns it).</summary>
    private sealed class ConstantNode : Node
    {
        private readonly object _value;

        public ConstantNode(PortType type, object value)
        {
            _value = value;
            AddOutput("out", "Value", type);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            switch (_value)
            {
                case Mat mat:
                    mat.CopyTo(outputs.CreateImage("out"));
                    break;
                case double number:
                    outputs.SetNumber("out", number);
                    break;
                case MeasurementTable table:
                    outputs.SetTable("out", table);
                    break;
            }
        }
    }

    public static TheoryData<string> NodesWithImageInputs()
    {
        var data = new TheoryData<string>();
        foreach (NodeDescriptor node in NodeRegistry.CreateDefault().Nodes.Where(d => !d.IsHidden))
        {
            if (node.Create().Inputs.Any(p => p.Type is not (PortType.Number or PortType.Table)))
            {
                data.Add(node.TypeId);
            }
        }
        return data;
    }

    [Theory]
    [MemberData(nameof(NodesWithImageInputs))]
    public void Node_LeavesItsInputImagesUnchanged(string typeId)
    {
        string? problem = FindChangedInput(NodeRegistry.CreateDefault().Find(typeId)!.Create());

        Assert.True(problem is null, problem);
    }

    /// <summary>A node that writes into its input on purpose: the check above must notice it.</summary>
    private sealed class ScribblingNode : Node
    {
        public ScribblingNode()
        {
            AddInput("in", "Image", PortType.Image);
            AddOutput("out", "Image", PortType.Image);
        }

        protected override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
        {
            Mat input = inputs.GetImage("in");
            input.SetTo(Scalar.All(0)); // the forbidden thing
            input.CopyTo(outputs.CreateImage("out"));
        }
    }

    [Fact]
    public void ContractCheck_DetectsANodeThatWritesIntoItsInput()
    {
        Assert.NotNull(FindChangedInput(new ScribblingNode()));
    }

    /// <summary>Evaluates the node on sample inputs; describes the first input it changed, or null.</summary>
    private static string? FindChangedInput(Node node)
    {
        using Samples samples = Samples.Create();
        var graph = new Graph();
        graph.AddNode(node);
        var sources = new List<(ConstantNode Source, Mat Original)>();
        foreach (PortDefinition input in node.Inputs)
        {
            (object value, PortType type) = samples.For(input.Type);
            var source = graph.AddNode(new ConstantNode(type, value));
            Assert.True(graph.Connect(source.Id, "out", node.Id, input.Id).IsSuccess);
            if (value is Mat original)
            {
                sources.Add((source, original));
            }
        }

        // Whether the node succeeds with these samples does not matter here - only that it did not write into them.
        using EvaluationCache cache = GraphEvaluator.Evaluate(graph);

        foreach ((ConstantNode source, Mat original) in sources)
        {
            // Never a null Mat into OpenCV (a native crash takes the whole test run down): the source always succeeds.
            Mat after = cache.GetImage(source.Id, "out") ?? throw new InvalidOperationException("The sample source produced nothing.");
            if (Cv2.Norm(original, after, NormTypes.L1) != 0)
            {
                return $"'{node.GetType().Name}' changed its input image (outcome: {cache.GetOutcome(node.Id)?.Status} " +
                       $"{cache.GetOutcome(node.Id)?.Message}).";
            }
        }
        return null;
    }

    /// <summary>One sample of every port type: a colour pattern, its gray version, a mask with blobs, their labels.</summary>
    private sealed class Samples : IDisposable
    {
        private Mat _image = null!, _gray = null!, _mask = null!, _labels = null!;

        public static Samples Create()
        {
            var samples = new Samples { _image = new Mat(48, 48, MatType.CV_8UC3) };
            for (int y = 0; y < 48; y++)
            {
                for (int x = 0; x < 48; x++)
                {
                    samples._image.Set(y, x, new Vec3b((byte)(x * 5), (byte)(y * 5), (byte)((x * y) % 256)));
                }
            }
            samples._gray = samples._image.CvtColor(ColorConversionCodes.BGR2GRAY);
            samples._mask = new Mat(48, 48, MatType.CV_8UC1, Scalar.All(0));
            Cv2.Circle(samples._mask, new Point(14, 14), 8, Scalar.All(255), -1);
            Cv2.Rectangle(samples._mask, new Rect(28, 26, 14, 16), Scalar.All(255), -1);
            samples._labels = new Mat();
            Cv2.ConnectedComponents(samples._mask, samples._labels, PixelConnectivity.Connectivity8, MatType.CV_32S);
            return samples;
        }

        public (object Value, PortType Type) For(PortType input) => input switch
        {
            PortType.Image => (_image, PortType.Image),
            PortType.GrayImage => (_gray, PortType.GrayImage),
            PortType.BinaryMask => (_mask, PortType.BinaryMask),
            PortType.Labels => (_labels, PortType.Labels),
            PortType.Number => (3.0, PortType.Number),
            _ => (new MeasurementTable(["Area"], [[10.0]]), PortType.Table)
        };

        public void Dispose()
        {
            _image.Dispose();
            _gray.Dispose();
            _mask.Dispose();
            _labels.Dispose();
        }
    }
}
