using System.ComponentModel;
using OpenCvSharp;
using VisionNodes.Core.Algorithms;
using VisionNodes.Core.Evaluation;
using VisionNodes.Core.Model;

namespace VisionNodes.Core.Nodes.Noise;

/// <summary>Random but REPEATABLE noise: the same seed gives the same pattern, on every run and machine.</summary>
internal static class NoiseRandom
{
    /// <summary>
    /// Seeds OpenCV's random generator (theRNG), which Randn / Randu draw from. It is PER THREAD, so parallel
    /// batch workers do not disturb each other's noise.
    /// </summary>
    /// <remarks>
    /// SetTheRNG sets the generator's STATE, and a state of 0 never leaves 0 (multiply-with-carry): seed 0 gave a
    /// degenerate "noise". OpenCV's own cv::RNG(seed) - and cv2.setRNGSeed in Python - turn 0 into 0xFFFFFFFF; the
    /// same here, so every seed gives real noise and an exported Python script gives exactly the same pixels.
    /// </remarks>
    public static void Seed(int seed) => Cv2.SetTheRNG(seed == 0 ? 0xFFFFFFFF : unchecked((ulong)seed));
}

/// <summary>The statistical kind of noise added by <see cref="AddNoiseNode"/>.</summary>
public enum NoiseKind
{
    [Description("Additive, bell-shaped (normal distribution): most pixels move a little, a few a lot - sensor and thermal noise.")]
    Gaussian,

    [Description("Additive, every value within a range equally likely (scaled to the same standard deviation as Gaussian) - e.g. rounding / quantization noise.")]
    Uniform,

    [Description("Multiplicative: the deviation grows with brightness - Sigma at white, none at black. Typical of radar and ultrasound images.")]
    Speckle
}

[Node("noise.add", "Add noise", Category = "Noise",
    Description = "Adds random noise to every pixel (Gaussian, uniform or speckle) - to test how filters and thresholds cope with it.")]
public sealed class AddNoiseNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public AddNoiseNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Follows the input, at most GrayImage: noise turns a 0/255 mask into gray values.
        AddOutput(OutputPort, "Noisy", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Kind")]
    public NoiseKind Kind { get => _kind; set => SetParameter(ref _kind, value); }
    private NoiseKind _kind = NoiseKind.Gaussian;

    [Param("Sigma", Min = 0, Max = 100, Description = "Standard deviation of the noise in gray levels (Speckle: at white).")]
    public double Sigma { get => _sigma; set => SetParameter(ref _sigma, value); }
    private double _sigma = 20;

    [Param("Seed", Min = 0, Max = 1000, Description = "Which random pattern: the same seed always gives the same noise; change it for another one.")]
    public int Seed { get => _seed; set => SetParameter(ref _seed, value); }
    private int _seed = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double sigma = Sigma;
        if (!(sigma >= 0)) // also rejects NaN
        {
            throw new ArgumentOutOfRangeException(nameof(Sigma), sigma, "Sigma must not be negative.");
        }
        Mat input = inputs.GetImage(InputPort);

        // In float, so values may go below 0 and above 255 for a moment; the final ConvertTo clips them.
        // ConvertTo keeps the number of channels: a colour image gets independent noise in every channel.
        using var values = new Mat();
        input.ConvertTo(values, MatType.CV_32F);
        using var noise = new Mat(values.Size(), values.Type());

        NoiseRandom.Seed(Seed);
        switch (Kind)
        {
            case NoiseKind.Gaussian:
                Cv2.Randn(noise, Scalar.All(0), Scalar.All(sigma));
                Cv2.Add(values, noise, values);
                break;
            case NoiseKind.Uniform:
                // A uniform distribution on [-a, a] has standard deviation a / sqrt(3): this "a" makes it Sigma.
                double a = sigma * Math.Sqrt(3);
                Cv2.Randu(noise, Scalar.All(-a), Scalar.All(a));
                Cv2.Add(values, noise, values);
                break;
            case NoiseKind.Speckle:
                // out = in + in * n,  n ~ N(0, Sigma / 255): at white (255) the deviation is Sigma, at black 0.
                Cv2.Randn(noise, Scalar.All(0), Scalar.All(sigma / 255));
                Cv2.Multiply(values, noise, noise);
                Cv2.Add(values, noise, values);
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(Kind), Kind, null);
        }
        values.ConvertTo(outputs.CreateImage(OutputPort), MatType.CV_8U); // rounds and clips to 0..255
    }
}

[Node("noise.salt-pepper", "Salt & pepper", Category = "Noise",
    Description = "Turns random pixels white (salt) or black (pepper): impulse noise, the classic test for the median filter. A mask stays a mask.")]
public sealed class SaltAndPepperNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public SaltAndPepperNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // White and black pixels keep a 0/255 mask a mask, so the output follows the input down to BinaryMask
        // (like Invert): mask in -> mask out, gray -> gray, colour -> colour.
        AddOutput(OutputPort, "Noisy", PortType.BinaryMask, typeFrom: [InputPort]);
    }

    [Param("Amount", Min = 0, Max = 0.5, Description = "Share of the pixels that are changed: 0.05 = 5 %.")]
    public double Amount { get => _amount; set => SetParameter(ref _amount, value); }
    private double _amount = 0.05;

    [Param("Salt share", Min = 0, Max = 1, Description = "Of the changed pixels, the share that becomes white (the rest black): 1 = salt only, 0 = pepper only.")]
    public double SaltShare { get => _saltShare; set => SetParameter(ref _saltShare, value); }
    private double _saltShare = 0.5;

    [Param("Seed", Min = 0, Max = 1000, Description = "Which random pattern: the same seed always gives the same pixels; change it for another one.")]
    public int Seed { get => _seed; set => SetParameter(ref _seed, value); }
    private int _seed = 1;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double amount = Amount, saltShare = SaltShare;
        if (!(amount is >= 0 and <= 1) || !(saltShare is >= 0 and <= 1))
        {
            throw new ArgumentOutOfRangeException(nameof(Amount), "Amount and Salt share must be between 0 and 1.");
        }
        Mat input = inputs.GetImage(InputPort);

        // One random number 0..1 per PIXEL (not per channel: a pixel becomes fully white or black, also in
        // colour). Below Amount * SaltShare -> salt; from there up to Amount -> pepper; the rest stays.
        using var random = new Mat(input.Rows, input.Cols, MatType.CV_32FC1);
        NoiseRandom.Seed(Seed);
        Cv2.Randu(random, Scalar.All(0), Scalar.All(1));

        using var salt = new Mat();
        using var changed = new Mat();
        using var pepper = new Mat();
        Cv2.Compare(random, Scalar.All(amount * saltShare), salt, CmpTypes.LT);
        Cv2.Compare(random, Scalar.All(amount), changed, CmpTypes.LT);
        Cv2.BitwiseXor(changed, salt, pepper); // changed but not salt (every salt pixel is also "changed")

        Mat output = outputs.CreateImage(OutputPort);
        input.CopyTo(output); // the input is borrowed: work on a copy
        output.SetTo(Scalar.All(255), salt);
        output.SetTo(Scalar.All(0), pepper);
    }
}

[Node("noise.denoise-nlm", "Denoise (non-local means)", Category = "Noise",
    Description = "Removes noise by averaging SIMILAR patches from all around, not just neighbours: smooth areas get clean, edges and texture stay.")]
public sealed class NonLocalMeansNode : Node
{
    public const string InputPort = "in";
    public const string OutputPort = "out";

    public NonLocalMeansNode()
    {
        AddInput(InputPort, "Image", PortType.Image);
        // Follows the input, at most GrayImage: averaging turns a 0/255 mask into gray values.
        AddOutput(OutputPort, "Denoised", PortType.GrayImage, typeFrom: [InputPort]);
    }

    [Param("Strength", Min = 1, Max = 50, Description = "How strongly to smooth (h). About the noise's standard deviation (Add noise: Sigma); more removes more noise, but also fine detail.")]
    public double Strength { get => _strength; set => SetParameter(ref _strength, value); }
    private double _strength = 10;

    [Param("Colour strength", Min = 1, Max = 50, Description = "Colour images only: the same for the colour components (Strength is used for brightness).")]
    public double ColourStrength { get => _colourStrength; set => SetParameter(ref _colourStrength, value); }
    private double _colourStrength = 10;

    [Param("Patch radius", Min = 1, Max = 5, Description = "Size of the patches that are compared: 2 x radius + 1 pixels (3 -> 7 x 7, recommended).")]
    public int PatchRadius { get => _patchRadius; set => SetParameter(ref _patchRadius, value); }
    private int _patchRadius = 3;

    [Param("Search radius", Min = 3, Max = 20, Description = "How far to look for similar patches: 2 x radius + 1 pixels (10 -> 21 x 21). Bigger is better but slower - the time grows with its square.")]
    public int SearchRadius { get => _searchRadius; set => SetParameter(ref _searchRadius, value); }
    private int _searchRadius = 10;

    protected internal override void Evaluate(NodeInputs inputs, NodeOutputs outputs, CancellationToken cancellationToken)
    {
        double strength = Strength, colourStrength = ColourStrength;
        int patchRadius = PatchRadius, searchRadius = SearchRadius;
        if (!(strength > 0) || !(colourStrength > 0))
        {
            throw new ArgumentOutOfRangeException(nameof(Strength), "Strength and Colour strength must be greater than 0.");
        }
        ArgumentOutOfRangeException.ThrowIfLessThan(patchRadius, 1, nameof(PatchRadius));
        if (searchRadius < patchRadius)
        {
            throw new ArgumentOutOfRangeException(nameof(SearchRadius), searchRadius, "Search radius must be at least the patch radius.");
        }

        // OpenCV wants odd window SIZES (a patch has a centre pixel). Radii can only give odd sizes.
        int patchSize = 2 * patchRadius + 1, searchSize = 2 * searchRadius + 1;
        Mat input = inputs.GetImage(InputPort);
        Mat output = outputs.CreateImage(OutputPort);
        if (input.Channels() == 1)
        {
            Cv2.FastNlMeansDenoising(input, output, (float)strength, patchSize, searchSize);
            return;
        }

        // Colour: OpenCV converts to Lab and denoises brightness (L) with Strength and the colour components
        // (a, b) with Colour strength - colour noise can be removed harder without blurring the shapes.
        // BGRA: the transparency is dropped (the colour version takes exactly 3 channels).
        Mat colour = InputMatching.WithChannels(input, 3, out Mat? converted);
        using Mat? ownedColour = converted;
        Cv2.FastNlMeansDenoisingColored(colour, output, (float)strength, (float)colourStrength, patchSize, searchSize);
    }
}
