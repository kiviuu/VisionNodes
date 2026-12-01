namespace VisionNodes.Core.Model;

/// <summary>
/// Compatibility rules between port types ("can an output of type X feed an input of type Y?").
/// </summary>
public static class PortTypeExtensions
{
    /// <summary>
    /// Returns true when data of type <paramref name="source"/> can be connected
    /// to an input that expects <paramref name="target"/>.
    /// </summary>
    /// <remarks>
    /// The image types form an "is-a" hierarchy, like class inheritance:
    /// <code>
    /// BinaryMask  is-a  GrayImage  is-a  Image
    /// </code>
    /// A more specific type may go where a more general one is expected (a mask can be
    /// blurred like any image), but never the other way round: an arbitrary gray image
    /// is NOT a valid mask, it has to go through a threshold node first.
    /// This is the same rule as passing a derived class where a base class is expected
    /// (Liskov substitution principle).
    /// Labels and Number are separate worlds and only connect to themselves.
    /// </remarks>
    public static bool CanConnectTo(this PortType source, PortType target) => (source, target) switch
    {
        // Tuple pattern: one readable table instead of nested if/else.
        _ when source == target => true,
        (PortType.GrayImage, PortType.Image) => true,
        (PortType.BinaryMask, PortType.Image) => true,
        (PortType.BinaryMask, PortType.GrayImage) => true,
        _ => false
    };

    /// <summary>
    /// Every type an input of type <paramref name="inputType"/> accepts, in declaration order:
    /// Image -> [Image, GrayImage, BinaryMask], GrayImage -> [GrayImage, BinaryMask], Labels -> [Labels].
    /// The editor draws an input as a circle split into these colours.
    /// </summary>
    public static IReadOnlyList<PortType> AcceptedTypes(this PortType inputType) =>
        Enum.GetValues<PortType>().Where(t => t.CanConnectTo(inputType)).ToList();

    /// <summary>True for the image chain Image / GrayImage / BinaryMask (not Labels, not Number).</summary>
    public static bool IsImageChain(this PortType type) =>
        type is PortType.Image or PortType.GrayImage or PortType.BinaryMask;

    /// <summary>
    /// The MORE GENERAL of two image types, i.e. the narrowest type that both fit into:
    /// <code>
    /// Widen(BinaryMask, GrayImage) = GrayImage      Widen(GrayImage, Image) = Image
    /// Widen(BinaryMask, BinaryMask) = BinaryMask    Widen(Image, GrayImage) = Image
    /// </code>
    /// Used for outputs whose type follows an input: "Gaussian blur" is
    /// Widen(what comes in, GrayImage) - a blurred mask is no longer a mask, but a blurred gray image
    /// is still gray and a blurred colour image still colour.
    /// </summary>
    /// <remarks>
    /// On a chain (a total order) this is simply the maximum by generality. In type theory it is called
    /// the "join" or least upper bound.
    /// </remarks>
    public static PortType Widen(this PortType a, PortType b)
    {
        if (!a.IsImageChain() || !b.IsImageChain())
        {
            throw new ArgumentException($"Widen is defined for image types only, got {a} and {b}.");
        }
        // a can go where b is expected -> b is at least as general -> b is the answer, and vice versa.
        return a.CanConnectTo(b) ? b : a;
    }
}
